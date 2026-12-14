param(
    [string]$DllPath,
    [string]$GamePath,
    [string]$ProfilePath,
    [switch]$CheckDeps,
    [switch]$ValidateProfile
)

# R.E.P.O. Offline Mod Validator
# Validates a compiled mod DLL (or an entire Thunderstore profile) against the installed game & BepInEx assemblies WITHOUT launching Unity:
#   1. Binary IL Type/Method/Field resolution (catches MissingMethodException, MissingFieldException, TypeLoadException)
#   2. Harmony [HarmonyPatch] target & Prefix/Postfix parameter validation
#   3. Traverse reflection field/method name & type validation
#   4. PhotonView.RPC [PunRPC] target validation
#   5. Optional Thunderstore dependency freshness & deprecation check (-CheckDeps)
#   6. Optional full-profile scan across all installed BepInEx plugins (-ValidateProfile)
#
# Usage:
#   .\ValidateMod.ps1
#   .\ValidateMod.ps1 -CheckDeps
#   .\ValidateMod.ps1 -ValidateProfile
#   .\ValidateMod.ps1 -DllPath "path\to\SomeOtherMod.dll"

$ErrorActionPreference = "Stop"

# 1. Resolve paths from .csproj if not explicitly provided
$csprojPath = Join-Path $PSScriptRoot "OmniExtractionToolkit\OmniExtractionToolkit.csproj"
if (Test-Path $csprojPath) {
    [xml]$csproj = Get-Content $csprojPath
    if (-not $GamePath) {
        $GamePath = ($csproj.Project.PropertyGroup.GamePath | Where-Object { $_ } | Select-Object -First 1)
    }
    if (-not $ProfilePath) {
        $ProfilePath = ($csproj.Project.PropertyGroup.ProfilePath | Where-Object { $_ } | Select-Object -First 1)
    }
}

if (-not $ValidateProfile) {
    if (-not $DllPath) {
        $DllPath = Join-Path $PSScriptRoot "OmniExtractionToolkit\bin\Debug\net48\OmniExtractionToolkit.dll"
    }

    if (-not (Test-Path $DllPath)) {
        Write-Error "Mod DLL not found at: $DllPath (run 'dotnet build' first)."
        exit 1
    }
}

$managedDir = Join-Path $GamePath "REPO_Data\Managed"
$bepCoreDir = Join-Path $ProfilePath "BepInEx\core"
$bepPluginsDir = Join-Path $ProfilePath "BepInEx\plugins"
$cecilPath = Join-Path $bepCoreDir "Mono.Cecil.dll"

if (-not (Test-Path $managedDir)) { Write-Error "Managed dir not found: $managedDir"; exit 1 }
if (-not (Test-Path $cecilPath)) { Write-Error "Mono.Cecil.dll not found at: $cecilPath"; exit 1 }

Write-Host "================================================" -ForegroundColor Cyan
Write-Host "      R.E.P.O. Offline Mod Validator            " -ForegroundColor Cyan
Write-Host "================================================" -ForegroundColor Cyan
if ($ValidateProfile) {
    Write-Host "Mode        : Full Profile Scan ($bepPluginsDir)" -ForegroundColor Gray
} else {
    Write-Host "Target DLL  : $DllPath" -ForegroundColor Gray
}
Write-Host "Game Managed: $managedDir" -ForegroundColor Gray
Write-Host "BepInEx Core: $bepCoreDir" -ForegroundColor Gray

# 2. Load Mono.Cecil and compile in-memory C# validator
Add-Type -Path $cecilPath

$validatorSource = @'
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;

public class ValidationReport
{
    public List<string> Errors { get; } = new List<string>();
    public List<string> Warnings { get; } = new List<string>();
    public List<string> Passes { get; } = new List<string>();
    public int TypesChecked;
    public int MethodsChecked;
    public int FieldsChecked;
    public int HarmonyPatchesChecked;
    public int TraverseChecks;
    public int RpcChecks;
}

public class StrictAssemblyResolver : BaseAssemblyResolver
{
    private readonly Dictionary<string, AssemblyDefinition> _cache = new Dictionary<string, AssemblyDefinition>(StringComparer.OrdinalIgnoreCase);

    public StrictAssemblyResolver(IEnumerable<string> searchDirs)
    {
        foreach (var dir in searchDirs)
        {
            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                AddSearchDirectory(dir);
        }
    }

    public override AssemblyDefinition Resolve(AssemblyNameReference name, ReaderParameters parameters)
    {
        if (_cache.TryGetValue(name.Name, out var cached))
            return cached;

        foreach (var dir in GetSearchDirectories())
        {
            var candidate = Path.Combine(dir, name.Name + ".dll");
            if (File.Exists(candidate))
            {
                var asm = AssemblyDefinition.ReadAssembly(candidate, new ReaderParameters { AssemblyResolver = this });
                _cache[name.Name] = asm;
                return asm;
            }
        }
        return base.Resolve(name, parameters);
    }

    protected override void Dispose(bool disposing)
    {
        foreach (var asm in _cache.Values) asm.Dispose();
        _cache.Clear();
        base.Dispose(disposing);
    }
}

public static class OfflineModValidator
{
    public static ValidationReport Validate(string dllPath, string managedDir, string bepCoreDir, string bepPluginsDir)
    {
        var report = new ValidationReport();
        var searchDirs = new List<string> { Path.GetDirectoryName(dllPath), managedDir, bepCoreDir };
        if (Directory.Exists(bepPluginsDir))
        {
            searchDirs.Add(bepPluginsDir);
            searchDirs.AddRange(Directory.GetDirectories(bepPluginsDir, "*", SearchOption.AllDirectories));
        }

        using (var resolver = new StrictAssemblyResolver(searchDirs))
        using (var modAsm = AssemblyDefinition.ReadAssembly(dllPath, new ReaderParameters { AssemblyResolver = resolver }))
        {
            var mod = modAsm.MainModule;
            AssemblyDefinition gameAsm = null;
            string gameDll = Path.Combine(managedDir, "Assembly-CSharp.dll");
            if (File.Exists(gameDll))
                gameAsm = AssemblyDefinition.ReadAssembly(gameDll, new ReaderParameters { AssemblyResolver = resolver });

            // Build lookup of all [PunRPC] methods in Assembly-CSharp and the mod assembly itself
            var punRpcMethods = new HashSet<string>(StringComparer.Ordinal);
            foreach (var asmMod in new[] { gameAsm?.MainModule, mod })
            {
                if (asmMod == null) continue;
                foreach (var t in GetAllTypes(asmMod))
                {
                    foreach (var m in t.Methods)
                    {
                        if (m.CustomAttributes.Any(a => a.AttributeType.Name == "PunRPC"))
                            punRpcMethods.Add(m.Name);
                    }
                }
            }

            // --- CHECK 1: Binary Type, Method & Field References ---
            var checkedTypes = new HashSet<string>();
            var checkedMethods = new HashSet<string>();
            var checkedFields = new HashSet<string>();

            foreach (var tr in mod.GetTypeReferences())
            {
                if (tr.Name == "<Module>") continue;
                if (!checkedTypes.Add(tr.FullName)) continue;
                report.TypesChecked++;
                try
                {
                    var resolved = tr.Resolve();
                    if (resolved == null)
                        report.Errors.Add($"[Missing Type] {tr.FullName} (from {tr.Scope?.Name})");
                }
                catch (Exception ex)
                {
                    report.Errors.Add($"[Type Resolve Error] {tr.FullName}: {ex.Message}");
                }
            }

            foreach (var type in GetAllTypes(mod))
            {
                foreach (var method in type.Methods)
                {
                    if (!method.HasBody) continue;
                    foreach (var instr in method.Body.Instructions)
                    {
                        if (instr.Operand is MethodReference mr)
                        {
                            if (mr.DeclaringType is ArrayType) continue;
                            var elemMr = mr is GenericInstanceMethod gim ? gim.ElementMethod : mr;
                            string key = elemMr.FullName;
                            if (!checkedMethods.Add(key)) continue;
                            report.MethodsChecked++;
                            try
                            {
                                var resolved = elemMr.Resolve();
                                if (resolved == null)
                                    report.Errors.Add($"[Missing Method] {elemMr.FullName} (referenced in {type.FullName}.{method.Name})");
                            }
                            catch (Exception ex)
                            {
                                report.Errors.Add($"[Method Resolve Error] {elemMr.FullName}: {ex.Message}");
                            }
                        }
                        else if (instr.Operand is FieldReference fr)
                        {
                            string key = fr.FullName;
                            if (!checkedFields.Add(key)) continue;
                            report.FieldsChecked++;
                            try
                            {
                                var resolved = fr.Resolve();
                                if (resolved == null)
                                    report.Errors.Add($"[Missing Field] {fr.FullName} (referenced in {type.FullName}.{method.Name})");
                            }
                            catch (Exception ex)
                            {
                                report.Errors.Add($"[Field Resolve Error] {fr.FullName}: {ex.Message}");
                            }
                        }
                    }
                }
            }

            // --- CHECK 2: Harmony Patches ---
            foreach (var type in GetAllTypes(mod))
            {
                var classPatchAttrs = type.CustomAttributes.Where(a => a.AttributeType.Name == "HarmonyPatch").ToList();
                TypeReference classTargetType = null;
                string classTargetMethod = null;
                ExtractHarmonyTarget(classPatchAttrs, ref classTargetType, ref classTargetMethod);

                foreach (var method in type.Methods)
                {
                    var methodPatchAttrs = method.CustomAttributes.Where(a => a.AttributeType.Name == "HarmonyPatch").ToList();
                    bool isHookAttr = method.CustomAttributes.Any(a =>
                        a.AttributeType.Name == "HarmonyPrefix" ||
                        a.AttributeType.Name == "HarmonyPostfix" ||
                        a.AttributeType.Name == "HarmonyTranspiler" ||
                        a.AttributeType.Name == "HarmonyFinalizer");
                    bool isHookName = classPatchAttrs.Count > 0 &&
                        (method.Name == "Prefix" || method.Name == "Postfix" || method.Name == "Transpiler" || method.Name == "Finalizer");

                    if (!isHookAttr && !isHookName && methodPatchAttrs.Count == 0) continue;

                    TypeReference targetTypeRef = classTargetType;
                    string targetMethodName = classTargetMethod;
                    ExtractHarmonyTarget(methodPatchAttrs, ref targetTypeRef, ref targetMethodName);

                    if (targetTypeRef == null || string.IsNullOrEmpty(targetMethodName))
                    {
                        if (isHookAttr || isHookName)
                            report.Warnings.Add($"[Harmony] Could not statically determine target for {type.Name}.{method.Name}");
                        continue;
                    }

                    report.HarmonyPatchesChecked++;
                    var targetTypeDef = targetTypeRef.Resolve();
                    if (targetTypeDef == null)
                    {
                        report.Errors.Add($"[Harmony] Target type not found: {targetTypeRef.FullName} (patch {type.Name}.{method.Name})");
                        continue;
                    }

                    var targetMethods = FindMethodsOnHierarchy(targetTypeDef, targetMethodName);
                    if (targetMethods.Count == 0)
                    {
                        report.Errors.Add($"[Harmony] Target method not found: {targetTypeDef.FullName}.{targetMethodName} (patch {type.Name}.{method.Name})");
                        continue;
                    }

                    bool isTranspiler = method.Name == "Transpiler" || method.CustomAttributes.Any(a => a.AttributeType.Name == "HarmonyTranspiler");
                    if (isTranspiler)
                    {
                        report.Passes.Add($"Harmony Transpiler: {targetTypeDef.Name}.{targetMethodName} <- {type.Name}.{method.Name}");
                        continue;
                    }

                    // Validate patch parameters against matched target method
                    bool paramOk = false;
                    string lastParamErr = null;
                    foreach (var tm in targetMethods)
                    {
                        string err = ValidateHarmonyParams(method, targetTypeDef, tm);
                        if (err == null)
                        {
                            paramOk = true;
                            break;
                        }
                        lastParamErr = err;
                    }

                    if (!paramOk)
                        report.Errors.Add($"[Harmony Params] {type.Name}.{method.Name} -> {targetTypeDef.Name}.{targetMethodName}: {lastParamErr}");
                    else
                        report.Passes.Add($"Harmony Patch OK: {targetTypeDef.Name}.{targetMethodName} <- {type.Name}.{method.Name}");
                }
            }

            // --- CHECK 3 & 4: Traverse Reflection & PhotonView.RPC Validation ---
            foreach (var type in GetAllTypes(mod))
            {
                foreach (var method in type.Methods)
                {
                    if (!method.HasBody) continue;
                    var instrs = method.Body.Instructions;
                    var localTraverseTypes = new Dictionary<int, TypeDefinition>();

                    for (int i = 0; i < instrs.Count; i++)
                    {
                        var instr = instrs[i];
                        if (!(instr.Operand is MethodReference mr)) continue;

                        // Track Traverse.Create(x) -> stloc
                        if (mr.DeclaringType.Name == "Traverse" && mr.Name == "Create")
                        {
                            var inferred = InferPushedType(instrs, i - 1, method);
                            if (inferred != null && i + 1 < instrs.Count && TryGetStlocIndex(instrs[i + 1], out int locIdx))
                            {
                                localTraverseTypes[locIdx] = inferred;
                            }
                        }

                        // Check Traverse.Field("name") / Traverse.Method("name")
                        if (mr.DeclaringType.Name == "Traverse" && (mr.Name == "Field" || mr.Name == "Method"))
                        {
                            string memberName = FindPrecedingStringLiteral(instrs, i);
                            if (string.IsNullOrEmpty(memberName)) continue;

                            TypeDefinition targetType = InferTraverseTarget(instrs, i, method, localTraverseTypes);
                            report.TraverseChecks++;

                            if (targetType == null)
                            {
                                report.Warnings.Add($"[Traverse] Could not infer target type for {mr.Name}(\"{memberName}\") in {type.Name}.{method.Name}");
                                continue;
                            }

                            if (mr.Name == "Field")
                            {
                                var fieldDef = FindFieldOnHierarchy(targetType, memberName);
                                if (fieldDef == null)
                                {
                                    report.Errors.Add($"[Traverse Missing Field] {targetType.FullName}.{memberName} (in {type.Name}.{method.Name})");
                                }
                                else
                                {
                                    // If Field<T>("name"), verify T matches field type
                                    if (mr is GenericInstanceMethod gim && gim.GenericArguments.Count == 1)
                                    {
                                        var expectedType = gim.GenericArguments[0];
                                        if (fieldDef.FieldType.FullName != expectedType.FullName && expectedType.FullName != "System.Object")
                                        {
                                            report.Errors.Add($"[Traverse Type Mismatch] {targetType.Name}.{memberName} is {fieldDef.FieldType.Name}, expected {expectedType.Name} (in {type.Name}.{method.Name})");
                                            continue;
                                        }
                                    }
                                    report.Passes.Add($"Traverse Field OK: {targetType.Name}.{memberName} ({fieldDef.FieldType.Name})");
                                }
                            }
                            else if (mr.Name == "Method")
                            {
                                var mDefs = FindMethodsOnHierarchy(targetType, memberName);
                                if (mDefs.Count == 0)
                                    report.Errors.Add($"[Traverse Missing Method] {targetType.FullName}.{memberName} (in {type.Name}.{method.Name})");
                                else
                                    report.Passes.Add($"Traverse Method OK: {targetType.Name}.{memberName}");
                            }
                        }

                        // Check PhotonView.RPC("MethodName", ...)
                        if (mr.DeclaringType.Name == "PhotonView" && mr.Name == "RPC")
                        {
                            string rpcName = FindPrecedingRpcStringLiteral(instrs, i);
                            if (!string.IsNullOrEmpty(rpcName))
                            {
                                report.RpcChecks++;
                                if (punRpcMethods.Contains(rpcName))
                                    report.Passes.Add($"Photon [PunRPC] OK: {rpcName} (called in {type.Name}.{method.Name})");
                                else
                                    report.Errors.Add($"[Missing PunRPC] PhotonView.RPC(\"{rpcName}\", ...) has NO matching [PunRPC] method in Assembly-CSharp (in {type.Name}.{method.Name})");
                            }
                        }
                    }
                }
            }

            if (gameAsm != null) gameAsm.Dispose();
        }

        return report;
    }

    private static IEnumerable<TypeDefinition> GetAllTypes(ModuleDefinition mod)
    {
        foreach (var t in mod.Types)
        {
            yield return t;
            foreach (var n in GetNestedRecursive(t)) yield return n;
        }
    }

    private static IEnumerable<TypeDefinition> GetNestedRecursive(TypeDefinition type)
    {
        foreach (var n in type.NestedTypes)
        {
            yield return n;
            foreach (var nn in GetNestedRecursive(n)) yield return nn;
        }
    }

    private static void ExtractHarmonyTarget(List<CustomAttribute> attrs, ref TypeReference targetType, ref string targetMethod)
    {
        foreach (var attr in attrs)
        {
            foreach (var arg in attr.ConstructorArguments)
            {
                if (arg.Type.FullName == "System.Type" && arg.Value is TypeReference tr)
                    targetType = tr;
                else if (arg.Type.FullName == "System.String" && arg.Value is string s)
                    targetMethod = s;
            }
        }
    }

    private static List<MethodDefinition> FindMethodsOnHierarchy(TypeDefinition type, string name)
    {
        var results = new List<MethodDefinition>();
        var cur = type;
        while (cur != null)
        {
            results.AddRange(cur.Methods.Where(m => m.Name == name));
            cur = cur.BaseType?.Resolve();
        }
        return results;
    }

    private static FieldDefinition FindFieldOnHierarchy(TypeDefinition type, string name)
    {
        var cur = type;
        while (cur != null)
        {
            var f = cur.Fields.FirstOrDefault(x => x.Name == name);
            if (f != null) return f;
            cur = cur.BaseType?.Resolve();
        }
        return null;
    }

    private static string ValidateHarmonyParams(MethodDefinition patch, TypeDefinition targetType, MethodDefinition target)
    {
        foreach (var p in patch.Parameters)
        {
            string name = p.Name;
            var pType = p.ParameterType is ByReferenceType brt ? brt.ElementType : p.ParameterType;

            if (name == "__instance")
            {
                if (!IsAssignable(targetType, pType))
                    return $"__instance type {pType.Name} incompatible with {targetType.Name}";
                continue;
            }
            if (name == "__result" || name == "__state" || name == "__args" || name == "__originalMethod" || name == "__runOriginal" || name == "__exception")
                continue;
            if (name.StartsWith("___"))
            {
                string fname = name.Substring(3);
                if (FindFieldOnHierarchy(targetType, fname) == null)
                    return $"injected field {name} not found on {targetType.Name}";
                continue;
            }

            var targetParam = target.Parameters.FirstOrDefault(tp => tp.Name == name);
            if (targetParam == null)
                return $"parameter '{name}' not found on {targetType.Name}.{target.Name}({string.Join(", ", target.Parameters.Select(x => x.ParameterType.Name + " " + x.Name))})";

            var tpType = targetParam.ParameterType is ByReferenceType tbr ? tbr.ElementType : targetParam.ParameterType;
            if (pType.FullName != tpType.FullName && pType.FullName != "System.Object")
                return $"parameter '{name}' type mismatch: patch has {pType.Name}, target has {tpType.Name}";
        }
        return null;
    }

    private static bool IsAssignable(TypeDefinition derived, TypeReference baseRef)
    {
        if (baseRef.FullName == "System.Object") return true;
        var cur = derived;
        while (cur != null)
        {
            if (cur.FullName == baseRef.FullName) return true;
            cur = cur.BaseType?.Resolve();
        }
        return false;
    }

    private static TypeDefinition InferPushedType(Mono.Collections.Generic.Collection<Instruction> instrs, int idx, MethodDefinition method)
    {
        if (idx < 0) return null;
        var ins = instrs[idx];
        // Handle box/castclass
        if (ins.OpCode == OpCodes.Box || ins.OpCode == OpCodes.Castclass)
            return InferPushedType(instrs, idx - 1, method);

        if (TryGetLdargIndex(ins, method, out int argIdx))
        {
            if (method.HasThis)
            {
                if (argIdx == 0) return method.DeclaringType;
                return method.Parameters[argIdx - 1].ParameterType.Resolve();
            }
            return method.Parameters[argIdx].ParameterType.Resolve();
        }
        if (TryGetLdlocIndex(ins, out int locIdx))
            return method.Body.Variables[locIdx].VariableType.Resolve();
        if (ins.Operand is FieldReference fr)
            return fr.FieldType.Resolve();
        if (ins.Operand is MethodReference mr)
            return mr.ReturnType.Resolve();
        return null;
    }

    private static TypeDefinition InferTraverseTarget(Mono.Collections.Generic.Collection<Instruction> instrs, int callIdx, MethodDefinition method, Dictionary<int, TypeDefinition> localTraverseTypes)
    {
        // Search backwards up to 8 instructions for either Traverse.Create(...) or ldloc of a tracked Traverse local
        for (int j = callIdx - 1; j >= Math.Max(0, callIdx - 10); j--)
        {
            var ins = instrs[j];
            if (ins.Operand is MethodReference mr && mr.DeclaringType.Name == "Traverse" && mr.Name == "Create")
                return InferPushedType(instrs, j - 1, method);
            if (TryGetLdlocIndex(ins, out int locIdx) && localTraverseTypes.TryGetValue(locIdx, out var td))
                return td;
        }
        return null;
    }

    private static string FindPrecedingStringLiteral(Mono.Collections.Generic.Collection<Instruction> instrs, int callIdx)
    {
        for (int j = callIdx - 1; j >= Math.Max(0, callIdx - 25); j--)
        {
            if (instrs[j].OpCode == OpCodes.Ldstr && instrs[j].Operand is string s)
                return s;
        }
        return null;
    }

    private static string FindPrecedingRpcStringLiteral(Mono.Collections.Generic.Collection<Instruction> instrs, int callIdx)
    {
        // PhotonView.RPC(string methodName, RpcTarget/Player target, params object[] parameters)
        // Skip backwards past the params object[] array construction (newarr System.Object) so we don't grab strings inside the RPC arguments.
        int searchFrom = callIdx - 1;
        for (int j = callIdx - 1; j >= Math.Max(0, callIdx - 60); j--)
        {
            if (instrs[j].OpCode == OpCodes.Newarr && instrs[j].Operand is TypeReference tr && tr.FullName == "System.Object")
            {
                searchFrom = j - 1;
                break;
            }
        }

        // The methodName ldstr sits just before RpcTarget / target player + array length push (within ~6 instructions before newarr)
        for (int j = searchFrom; j >= Math.Max(0, searchFrom - 6); j--)
        {
            if (instrs[j].OpCode == OpCodes.Ldstr && instrs[j].Operand is string s)
                return s;
        }
        return null;
    }

    private static bool TryGetStlocIndex(Instruction ins, out int idx)
    {
        idx = -1;
        if (ins.OpCode == OpCodes.Stloc_0) { idx = 0; return true; }
        if (ins.OpCode == OpCodes.Stloc_1) { idx = 1; return true; }
        if (ins.OpCode == OpCodes.Stloc_2) { idx = 2; return true; }
        if (ins.OpCode == OpCodes.Stloc_3) { idx = 3; return true; }
        if ((ins.OpCode == OpCodes.Stloc || ins.OpCode == OpCodes.Stloc_S) && ins.Operand is VariableDefinition vd) { idx = vd.Index; return true; }
        return false;
    }

    private static bool TryGetLdlocIndex(Instruction ins, out int idx)
    {
        idx = -1;
        if (ins.OpCode == OpCodes.Ldloc_0) { idx = 0; return true; }
        if (ins.OpCode == OpCodes.Ldloc_1) { idx = 1; return true; }
        if (ins.OpCode == OpCodes.Ldloc_2) { idx = 2; return true; }
        if (ins.OpCode == OpCodes.Ldloc_3) { idx = 3; return true; }
        if ((ins.OpCode == OpCodes.Ldloc || ins.OpCode == OpCodes.Ldloc_S) && ins.Operand is VariableDefinition vd) { idx = vd.Index; return true; }
        return false;
    }

    private static bool TryGetLdargIndex(Instruction ins, MethodDefinition method, out int idx)
    {
        idx = -1;
        if (ins.OpCode == OpCodes.Ldarg_0) { idx = 0; return true; }
        if (ins.OpCode == OpCodes.Ldarg_1) { idx = 1; return true; }
        if (ins.OpCode == OpCodes.Ldarg_2) { idx = 2; return true; }
        if (ins.OpCode == OpCodes.Ldarg_3) { idx = 3; return true; }
        if ((ins.OpCode == OpCodes.Ldarg || ins.OpCode == OpCodes.Ldarg_S) && ins.Operand is ParameterDefinition pd) { idx = pd.Index + (method.HasThis ? 1 : 0); return true; }
        return false;
    }
}
'@

if (-not ("OfflineModValidator" -as [type])) {
    Add-Type -TypeDefinition $validatorSource -ReferencedAssemblies @($cecilPath, "mscorlib", "netstandard", "System.Linq", "System.Collections", "System.Runtime")
}

if ($ValidateProfile) {
    if (-not (Test-Path $bepPluginsDir)) {
        Write-Error "BepInEx plugins directory not found: $bepPluginsDir"
        exit 1
    }
    $pluginDlls = Get-ChildItem -Path $bepPluginsDir -Filter "*.dll" -Recurse | Sort-Object FullName
    Write-Host "`nScanning $($pluginDlls.Count) plugin DLL(s) in profile..." -ForegroundColor Yellow

    $totalErrors = 0
    foreach ($dll in $pluginDlls) {
        $rel = $dll.FullName.Substring($bepPluginsDir.Length).TrimStart('\')
        $r = [OfflineModValidator]::Validate($dll.FullName, $managedDir, $bepCoreDir, $bepPluginsDir)
        if ($r.Errors.Count -eq 0) {
            Write-Host "  [PASS] $rel (Types:$($r.TypesChecked) Methods:$($r.MethodsChecked) Fields:$($r.FieldsChecked) Patches:$($r.HarmonyPatchesChecked) Traverse:$($r.TraverseChecks) RPCs:$($r.RpcChecks))" -ForegroundColor Green
        } else {
            Write-Host "  [FAIL] $rel ($($r.Errors.Count) error(s))" -ForegroundColor Red
            foreach ($e in $r.Errors) { Write-Host "         $e" -ForegroundColor Red }
            $totalErrors += $r.Errors.Count
        }
    }

    Write-Host ""
    if ($totalErrors -gt 0) {
        Write-Host "PROFILE VALIDATION FAILED with $totalErrors error(s)." -ForegroundColor Red
        exit 1
    } else {
        Write-Host "PROFILE VALIDATION PASSED! All $($pluginDlls.Count) plugin(s) resolved cleanly." -ForegroundColor Green
        exit 0
    }
}

Write-Host "`nRunning offline binary, Harmony, Traverse & Photon RPC checks..." -ForegroundColor Yellow
$report = [OfflineModValidator]::Validate($DllPath, $managedDir, $bepCoreDir, $bepPluginsDir)

Write-Host "`n--- Summary ---" -ForegroundColor Cyan
Write-Host "  Types Resolved       : $($report.TypesChecked)"
Write-Host "  Methods Resolved     : $($report.MethodsChecked)"
Write-Host "  Fields Resolved      : $($report.FieldsChecked)"
Write-Host "  Harmony Patches      : $($report.HarmonyPatchesChecked)"
Write-Host "  Traverse Reflections : $($report.TraverseChecks)"
Write-Host "  Photon [PunRPC] Calls: $($report.RpcChecks)"

if ($report.Passes.Count -gt 0) {
    Write-Host "`n--- Verified Hooks & Reflections ---" -ForegroundColor Green
    foreach ($p in $report.Passes) { Write-Host "  [OK] $p" -ForegroundColor Green }
}

if ($report.Warnings.Count -gt 0) {
    Write-Host "`n--- Warnings ($($report.Warnings.Count)) ---" -ForegroundColor Yellow
    foreach ($w in $report.Warnings) { Write-Host "  [WARN] $w" -ForegroundColor Yellow }
}

if ($report.Errors.Count -gt 0) {
    Write-Host "`n--- ERRORS ($($report.Errors.Count)) ---" -ForegroundColor Red
    foreach ($e in $report.Errors) { Write-Host "  [FAIL] $e" -ForegroundColor Red }
}

# 3. Optional Thunderstore dependency check
$depIssues = 0
if ($CheckDeps) {
    Write-Host "`n--- Thunderstore Dependency Check ---" -ForegroundColor Cyan
    $manifestPath = Join-Path $PSScriptRoot "OmniExtractionToolkit\manifest.json"
    if (Test-Path $manifestPath) {
        $manifest = Get-Content $manifestPath -Raw | ConvertFrom-Json
        foreach ($dep in $manifest.dependencies) {
            $parts = $dep -split "-"
            if ($parts.Length -ge 3) {
                $ns = $parts[0]
                $ver = $parts[-1]
                $name = ($parts[1..($parts.Length - 2)] -join "-")
                try {
                    $resp = Invoke-RestMethod -Uri "https://thunderstore.io/api/experimental/package/$ns/$name/" -TimeoutSec 10
                    $latest = $resp.latest.version_number
                    if ($resp.is_deprecated) {
                        Write-Host "  [DEPRECATED] $dep -> Latest $latest is deprecated! (Deps: $($resp.latest.dependencies -join ', '))" -ForegroundColor Red
                        $depIssues++
                    } elseif ($latest -ne $ver) {
                        Write-Host "  [OUTDATED]   $dep -> Latest is $latest (Updated $($resp.latest.date_created))" -ForegroundColor Yellow
                        $depIssues++
                    } else {
                        Write-Host "  [UP TO DATE] $dep" -ForegroundColor Green
                    }
                } catch {
                    Write-Host "  [WARN] Could not query Thunderstore for $dep" -ForegroundColor Yellow
                }
            }
        }
    }
}

Write-Host ""
if ($report.Errors.Count -gt 0) {
    Write-Host "VALIDATION FAILED with $($report.Errors.Count) error(s)." -ForegroundColor Red
    exit 1
} else {
    Write-Host "VALIDATION PASSED! (0 binary/Harmony/reflection errors)" -ForegroundColor Green
    if ($depIssues -gt 0) {
        Write-Host "Note: $depIssues dependency update(s) recommended in manifest.json." -ForegroundColor Yellow
    }
    exit 0
}
