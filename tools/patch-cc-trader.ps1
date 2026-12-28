param(
    [string]$Dll = "D:\steam\steamapps\common\Casualties Unknown\BepInEx\plugins\CasualtiesConsumed.dll"
)

# 第四轮补丁：修「吞下商人」，原因是游戏 1.0.2 里 PlayerCamera.lastTrader 只在
# TraderScript.OnWillRenderObject 的特定条件下赋值（!hostile && build.health > 200），
# 而模组的 UpdateSuccessChance() 第一行就解引用 lastTrader → NRE → 点击回调直接中断。
#
# 做法（不新增分支到既有方法里，风险最低）：
#   1) Patch_PlayerCamera_ToggleTradeMenu.Postfix 整体重写为：
#        if (__instance.currentTrader != null) __instance.lastTrader = __instance.currentTrader;
#      这样开菜单时就把 lastTrader 补上，模组后续代码都能拿到交易对象。
#   2) TraderVoreInteraction.UpdateSuccessChance() 整体改成空实现（只负责按钮上色，
#      而且模组里 failChance 从没被赋值，判定本来就恒成功），避免它再抛异常。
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

# ---- 找到两个类型 ----
$interaction = $null
$postfixType = $null
foreach ($t in $module.GetTypes()) {
    if ($t.FullName -eq "CasualtiesConsumed.Interface.TraderVoreInteraction") { $interaction = $t }
    if ($t.FullName -eq "CasualtiesConsumed.Patches.Patch_PlayerCamera_ToggleTradeMenu") { $postfixType = $t }
}
if ($null -eq $interaction) { throw "找不到 TraderVoreInteraction" }
if ($null -eq $postfixType) { throw "找不到 Patch_PlayerCamera_ToggleTradeMenu" }

# ---- 找 PlayerCamera 类型引用（模组里已有）----
$playerCameraType = $null
foreach ($t in $module.GetTypes()) {
    foreach ($m in $t.Methods) {
        if (-not $m.HasBody) { continue }
        foreach ($ins in $m.Body.Instructions) {
            $fr = $ins.Operand -as [Mono.Cecil.FieldReference]
            if ($null -ne $fr -and $fr.DeclaringType.Name -eq "PlayerCamera" -and $fr.Name -eq "lastTrader") {
                $playerCameraType = $fr.DeclaringType
                break
            }
        }
        if ($playerCameraType) { break }
    }
    if ($playerCameraType) { break }
}
if (-not $playerCameraType) { throw "找不到 PlayerCamera::lastTrader 的字段引用，无法构造补丁" }

# 用导入后的 FieldDefinition 生成属于本模块的引用（直接用外部 FieldReference 会报
# "declared in another module and needs to be imported"）
$lastDef = $playerCameraType.Resolve()
if ($null -eq $lastDef) { throw "解析不到 PlayerCamera 定义" }
$lastFieldDef = $lastDef.Fields | Where-Object { $_.Name -eq "lastTrader" } | Select-Object -First 1
$curFieldDef = $lastDef.Fields | Where-Object { $_.Name -eq "currentTrader" } | Select-Object -First 1
if ($null -eq $lastFieldDef) { throw "游戏 PlayerCamera 里没有 lastTrader 字段" }
if ($null -eq $curFieldDef) { throw "游戏 PlayerCamera 里没有 currentTrader 字段" }
$lastTraderRef = $module.ImportReference($lastFieldDef)
$currentTraderRef = $module.ImportReference($curFieldDef)

# ---- 1) 重写 Postfix ----
$postfix = $null
foreach ($m in $postfixType.Methods) { if ($m.Name -eq "Postfix") { $postfix = $m } }
if ($null -eq $postfix) { throw "找不到 Postfix 方法" }

$body = New-Object Mono.Cecil.Cil.MethodBody($postfix)
$il = $body.GetILProcessor()
$ret = $il.Create([Mono.Cecil.Cil.OpCodes]::Ret)
$brfalse = $il.Create([Mono.Cecil.Cil.OpCodes]::Brfalse_S, $ret)
$il.Append($il.Create([Mono.Cecil.Cil.OpCodes]::Ldarg_0))
$il.Append($il.Create([Mono.Cecil.Cil.OpCodes]::Ldfld, $currentTraderRef))
$il.Append($brfalse)
$il.Append($il.Create([Mono.Cecil.Cil.OpCodes]::Ldarg_0))
$il.Append($il.Create([Mono.Cecil.Cil.OpCodes]::Ldarg_0))
$il.Append($il.Create([Mono.Cecil.Cil.OpCodes]::Ldfld, $currentTraderRef))
$il.Append($il.Create([Mono.Cecil.Cil.OpCodes]::Stfld, $lastTraderRef))
$il.Append($ret)
$body.MaxStackSize = 8
$body.InitLocals = $false
$postfix.Body = $body

# ---- 2) UpdateSuccessChance 改成空实现 ----
$update = $null
foreach ($m in $interaction.Methods) { if ($m.Name -eq "UpdateSuccessChance") { $update = $m } }
if ($null -eq $update) { throw "找不到 UpdateSuccessChance 方法" }
$body2 = New-Object Mono.Cecil.Cil.MethodBody($update)
$il2 = $body2.GetILProcessor()
$il2.Append($il2.Create([Mono.Cecil.Cil.OpCodes]::Ret))
$body2.MaxStackSize = 1
$body2.InitLocals = $false
$update.Body = $body2

$bak = "$Dll.bak-trader"
if (-not (Test-Path $bak)) { Copy-Item $Dll $bak -Force }
$tmp = "$Dll.new"
$asm.Write($tmp)
$asm.Dispose()
Move-Item -Path $tmp -Destination $Dll -Force
Write-Output ("补丁完成：" + $Dll + "（" + (Get-Item $Dll).Length + " 字节）")
Write-Output ("备份：" + $bak)
