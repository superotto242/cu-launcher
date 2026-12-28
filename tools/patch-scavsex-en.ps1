# 把 ScavPrototypeSexMod.dll 的英文语言资源替换成中文
# 用法：powershell -File patch-scavsex-en.ps1
#   读：游戏里当前的 ScavPrototypeSexMod.dll（已被打过 zh-cn 别名 + Inject 强制 zh-cn）
#   写：同目录 ScavPrototypeSexMod.dll（先备份成 .bak-en）
# 原理：模组把语言装进 Dictionary，界面上取不到中文时往往回退到 en.json；
#       直接把 en.json / dialogueEn.json 的内容换成中文，任何回退路径都会显示中文。

$ErrorActionPreference = 'Stop'

$gameRoot = 'D:\steam\steamapps\common\Casualties Unknown'
$dll      = Join-Path $gameRoot 'BepInEx\plugins\ScavPrototypeSexMod.dll'
$cecil    = 'D:\SUPEROTTO\deepseek专用工作区\工作区3\CUL启动器\源码\dist\Mono.Cecil.dll'
$locDir   = 'D:\SUPEROTTO\deepseek专用工作区\工作区3\CUL启动器\源码\localization\scavsex'

Add-Type -Path $cecil

function Get-ResourceBytes([string]$path) {
    $bytes = [System.IO.File]::ReadAllBytes($path)
    if ($bytes.Length -ge 3 -and $bytes[0] -eq 0xEF -and $bytes[1] -eq 0xBB -and $bytes[2] -eq 0xBF) {
        $bytes = $bytes[3..($bytes.Length - 1)]
    }
    return ,$bytes
}

$zhMain = Get-ResourceBytes (Join-Path $locDir 'zh-CN.full.json')
$zhDia  = Get-ResourceBytes (Join-Path $locDir 'Dialogue-zh-CN.json')

Copy-Item $dll ($dll + '.bak-en') -Force

$resolver = New-Object Mono.Cecil.DefaultAssemblyResolver
[void]$resolver.AddSearchDirectory((Join-Path $gameRoot 'CasualtiesUnknown_Data\Managed'))
[void]$resolver.AddSearchDirectory((Join-Path $gameRoot 'BepInEx\core'))
[void]$resolver.AddSearchDirectory((Join-Path $gameRoot 'BepInEx\plugins'))
$pars = New-Object Mono.Cecil.ReaderParameters
$pars.AssemblyResolver = $resolver
$pars.ReadSymbols = $false

$asm = [Mono.Cecil.AssemblyDefinition]::ReadAssembly($dll, $pars)
$mod = $asm.MainModule

# 1) 删掉旧的英文资源
for ($i = $mod.Resources.Count - 1; $i -ge 0; $i--) {
    $n = $mod.Resources[$i].Name
    if ($n -eq 'ScavPrototypeSexMod.Assets.Locale.en.json' -or $n -eq 'ScavPrototypeSexMod.Assets.Locale.dialogueEn.json') {
        $mod.Resources.RemoveAt($i)
        Write-Host ("移除 " + $n)
    }
}

# 2) 用中文内容顶替同名资源
function Add-Embedded([string]$name, [byte[]]$data) {
    $ms = New-Object System.IO.MemoryStream(,$data)
    $r = New-Object Mono.Cecil.EmbeddedResource($name, [Mono.Cecil.ManifestResourceAttributes]::Public, $ms)
    $mod.Resources.Add($r)
    Write-Host ("写入 " + $name + "  " + $data.Length + " 字节")
}

Add-Embedded 'ScavPrototypeSexMod.Assets.Locale.en.json' $zhMain
Add-Embedded 'ScavPrototypeSexMod.Assets.Locale.dialogueEn.json' $zhDia

# Cecil 读时会持有文件句柄，先写到临时文件再替换，避免"文件被占用"
$tmp = $dll + '.new'
if (Test-Path $tmp) { Remove-Item $tmp -Force }
$asm.Write($tmp)
$asm.Dispose()
Move-Item $tmp $dll -Force

Write-Host ("完成：" + $dll + "  " + (Get-Item $dll).Length + " 字节")
Write-Host ("备份：" + $dll + ".bak-en")
