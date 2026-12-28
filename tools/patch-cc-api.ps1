param(
    [string]$Dll = "D:\steam\steamapps\common\Casualties Unknown\BepInEx\plugins\CasualtiesConsumed.dll"
)

# 第三轮补丁：游戏 1.0.2 把 BuildingEntity.health 从「public 字段」改成了「属性 _health + get/set」，
# 模组是按旧版编译的，IL 里是 ldfld/stfld BuildingEntity::health → 运行时 MissingFieldException，
# 每帧抛 1800+ 次，吞商人的 Postfix 直接中断。这里把字段访问改写成属性调用。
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

$count = 0
foreach ($type in $module.GetTypes()) {
    foreach ($method in $type.Methods) {
        if (-not $method.HasBody) { continue }
        foreach ($ins in $method.Body.Instructions) {
            $fr = $ins.Operand -as [Mono.Cecil.FieldReference]
            if ($null -eq $fr) { continue }
            if ($fr.Name -ne "health") { continue }
            if ($fr.DeclaringType.Name -ne "BuildingEntity") { continue }
            if ($ins.OpCode.Code -eq [Mono.Cecil.Cil.Code]::Ldfld) {
                $mr = New-Object Mono.Cecil.MethodReference("get_health", $module.TypeSystem.Single, $fr.DeclaringType)
                $mr.HasThis = $true
                $ins.OpCode = [Mono.Cecil.Cil.OpCodes]::Call
                $ins.Operand = $mr
                $count++
            }
            elseif ($ins.OpCode.Code -eq [Mono.Cecil.Cil.Code]::Stfld) {
                $mr = New-Object Mono.Cecil.MethodReference("set_health", $module.TypeSystem.Void, $fr.DeclaringType)
                $mr.HasThis = $true
                $mr.Parameters.Add((New-Object Mono.Cecil.ParameterDefinition("value", [Mono.Cecil.ParameterAttributes]::None, $module.TypeSystem.Single)))
                $ins.OpCode = [Mono.Cecil.Cil.OpCodes]::Call
                $ins.Operand = $mr
                $count++
            }
            elseif ($ins.OpCode.Code -eq [Mono.Cecil.Cil.Code]::Ldflda) {
                throw "遇到 ldflda BuildingEntity::health（需要取地址），脚本未处理"
            }
        }
    }
}

if ($count -eq 0) { throw "没有找到任何 BuildingEntity::health 字段访问，可能已经打过补丁" }

$tmp = "$Dll.new"
$asm.Write($tmp)
$asm.Dispose()
Move-Item -Path $tmp -Destination $Dll -Force
Write-Output ("已改写 " + $count + " 处 BuildingEntity::health 字段访问 → 属性 get/set")
Write-Output ("输出：" + $Dll + "（" + (Get-Item $Dll).Length + " 字节）")
