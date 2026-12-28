param(
    [string]$Dll = "D:\steam\steamapps\common\Casualties Unknown\BepInEx\plugins\CasualtiesConsumed.dll"
)

# 兼容性扫描：把模组 IL 里所有对「游戏程序集」的字段/方法引用试着 Resolve 一遍，
# 解不出来的多半是游戏更新后改名/改签名的成员（运行时就是 MissingFieldException / MissingMethodException）。
$ErrorActionPreference = "Stop"
Add-Type -Path "D:\SUPEROTTO\deepseek专用工作区\工作区3\CUL启动器\源码\dist\Mono.Cecil.dll"

$root = "D:\steam\steamapps\common\Casualties Unknown"
$resolver = New-Object Mono.Cecil.DefaultAssemblyResolver
$resolver.AddSearchDirectory("$root\CasualtiesUnknown_Data\Managed")
$resolver.AddSearchDirectory("$root\BepInEx\core")
$resolver.AddSearchDirectory("$root\BepInEx\plugins")
$rp = New-Object Mono.Cecil.ReaderParameters
$rp.AssemblyResolver = $resolver

$asm = [Mono.Cecil.AssemblyDefinition]::ReadAssembly($Dll, $rp)
$module = $asm.MainModule

$missing = @{}
$checked = 0

function Test-Member($member) {
    try {
        $r = $member.Resolve()
        if ($null -eq $r) { return $false }
        return $true
    } catch {
        return $false
    }
}

foreach ($type in $module.GetTypes()) {
    foreach ($method in $type.Methods) {
        if (-not $method.HasBody) { continue }
        foreach ($ins in $method.Body.Instructions) {
            $op = $ins.Operand
            if ($op -is [Mono.Cecil.FieldReference]) {
                $checked++
                if (-not (Test-Member $op)) {
                    $key = "FIELD  " + $op.DeclaringType.FullName + "::" + $op.Name
                    if (-not $missing.ContainsKey($key)) { $missing[$key] = $type.FullName + "." + $method.Name }
                }
            }
            elseif ($op -is [Mono.Cecil.MethodReference]) {
                $checked++
                if (-not (Test-Member $op)) {
                    $key = "METHOD " + $op.DeclaringType.FullName + "::" + $op.Name + "(" + (($op.Parameters | ForEach-Object { $_.ParameterType.Name }) -join ",") + ")"
                    if (-not $missing.ContainsKey($key)) { $missing[$key] = $type.FullName + "." + $method.Name }
                }
            }
        }
    }
}

$asm.Dispose()
Write-Output ("检查引用 " + $checked + " 处，解不出来的 " + $missing.Count + " 个：")
foreach ($k in ($missing.Keys | Sort-Object)) {
    Write-Output ("  " + $k + "    ← " + $missing[$k])
}
