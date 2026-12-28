param(
    [string]$Dll = "D:\steam\steamapps\common\Casualties Unknown\BepInEx\plugins\CasualtiesConsumed.dll"
)

# 第二轮补丁：VoreNetUtils 的单人分支忠实还原成「和 PlayerCamera.main.body 比较」，
# 而不是一律 return true —— 否则模组会把所有 NPC 都当成玩家本体，逐帧跑玩家逻辑，造成卡顿/假死。

$ErrorActionPreference = "Stop"
Add-Type -Path "D:\SUPEROTTO\deepseek专用工作区\工作区3\CUL启动器\源码\dist\Mono.Cecil.dll"

$root = "D:\steam\steamapps\common\Casualties Unknown"
$src = "$Dll.orig-krok"
if (-not (Test-Path $src)) { $src = $Dll }

$resolver = New-Object Mono.Cecil.DefaultAssemblyResolver
$resolver.AddSearchDirectory("$root\CasualtiesUnknown_Data\Managed")
$resolver.AddSearchDirectory("$root\BepInEx\core")
$resolver.AddSearchDirectory("$root\BepInEx\plugins")
$rp = New-Object Mono.Cecil.ReaderParameters
$rp.AssemblyResolver = $resolver

$asm = [Mono.Cecil.AssemblyDefinition]::ReadAssembly($src, $rp)
$module = $asm.MainModule

$target = $null
foreach ($t in $module.Types) {
    if ($t.FullName -eq "CasualtiesConsumed.Networking.VoreNetUtils") { $target = $t }
}
if ($null -eq $target) { throw "找不到 VoreNetUtils" }

$camType = $null
try {
    foreach ($r in $module.AssemblyReferences) {
        if ($r.Name -ne "Assembly-CSharp") { continue }
        $a = $resolver.Resolve($r)
        foreach ($t in $a.MainModule.Types) { if ($t.Name -eq "PlayerCamera") { $camType = $t } }
    }
} catch { Write-Output ("解析 Assembly-CSharp 失败: " + $_.Exception.Message) }
if (-not $camType) { throw "找不到 PlayerCamera 类型" }

$mainField = $null
$bodyField = $null
foreach ($f in $camType.Fields) {
    if ($f.Name -eq "main" -and $f.IsStatic) { $mainField = $module.ImportReference($f) }
    if ($f.Name -eq "body") { $bodyField = $module.ImportReference($f) }
}
if (-not $mainField -or -not $bodyField) { throw "找不到 PlayerCamera.main / .body" }

$opLdarg0 = [Mono.Cecil.Cil.OpCodes]::Ldarg_0
$opRet = [Mono.Cecil.Cil.OpCodes]::Ret

function New-EmptyBody([Mono.Cecil.MethodDefinition]$m) {
    $m.Body = New-Object Mono.Cecil.Cil.MethodBody($m)
    $m.Body.InitLocals = $false
    $m.Body.MaxStackSize = 8
}

foreach ($m in $target.Methods) {
    New-EmptyBody $m
    $ins = $m.Body.Instructions
    switch ($m.Name) {
        { $_ -in @("IsLocalBody", "IsPlayerBody") } {
            $ins.Add([Mono.Cecil.Cil.Instruction]::Create($opLdarg0))
            $ins.Add([Mono.Cecil.Cil.Instruction]::Create([Mono.Cecil.Cil.OpCodes]::Ldsfld, $mainField))
            $ins.Add([Mono.Cecil.Cil.Instruction]::Create([Mono.Cecil.Cil.OpCodes]::Ldfld, $bodyField))
            $ins.Add([Mono.Cecil.Cil.Instruction]::Create([Mono.Cecil.Cil.OpCodes]::Ceq))
            $ins.Add([Mono.Cecil.Cil.Instruction]::Create($opRet))
        }
        "GetClientIdFromBody" {
            $ins.Add([Mono.Cecil.Cil.Instruction]::Create([Mono.Cecil.Cil.OpCodes]::Ldc_I4_0))
            $ins.Add([Mono.Cecil.Cil.Instruction]::Create($opRet))
        }
        "GetBodyFromClientId" {
            $ins.Add([Mono.Cecil.Cil.Instruction]::Create([Mono.Cecil.Cil.OpCodes]::Ldsfld, $mainField))
            $ins.Add([Mono.Cecil.Cil.Instruction]::Create([Mono.Cecil.Cil.OpCodes]::Ldfld, $bodyField))
            $ins.Add([Mono.Cecil.Cil.Instruction]::Create($opRet))
        }
        "IsLocalHost" {
            $ins.Add([Mono.Cecil.Cil.Instruction]::Create([Mono.Cecil.Cil.OpCodes]::Ldc_I4_1))
            $ins.Add([Mono.Cecil.Cil.Instruction]::Create($opRet))
        }
        default {
            $ins.Add([Mono.Cecil.Cil.Instruction]::Create($opRet))
        }
    }
    Write-Output ("补丁：" + $m.Name)
}

$tmp = "$Dll.new"
$asm.Write($tmp)
$asm.Dispose()
$resolver.Dispose()
Move-Item -Force $tmp $Dll
Write-Output ("已写入 " + $Dll)
