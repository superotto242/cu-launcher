# 更新 ScavPrototypeSexMod.dll 里的中文语言资源（zh-CN.json / zh-cn.json / 对话）
# 用法：powershell -File patch-scavsex-zh.ps1
#   源：D:\SUPEROTTO\deepseek专用工作区\工作区3\CUL启动器\源码\localization\scavsex\zh-CN.full.json 与 Dialogue-zh-CN.json
#   写：游戏目录里的 ScavPrototypeSexMod.dll（先备份 .bak-zh）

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

Copy-Item $dll ($dll + '.bak-zh') -Force

$resolver = New-Object Mono.Cecil.DefaultAssemblyResolver
[void]$resolver.AddSearchDirectory((Join-Path $gameRoot 'CasualtiesUnknown_Data\Managed'))
[void]$resolver.AddSearchDirectory((Join-Path $gameRoot 'BepInEx\core'))
[void]$resolver.AddSearchDirectory((Join-Path $gameRoot 'BepInEx\plugins'))
$pars = New-Object Mono.Cecil.ReaderParameters
$pars.AssemblyResolver = $resolver
$pars.ReadSymbols = $false

$asm = [Mono.Cecil.AssemblyDefinition]::ReadAssembly($dll, $pars)
$mod = $asm.MainModule

$zhNames = @(
    'ScavPrototypeSexMod.Assets.Locale.zh-CN.json',
    'ScavPrototypeSexMod.Assets.Locale.zh-cn.json',
    'ScavPrototypeSexMod.Assets.Locale.Dialogue-zh-CN.json',
    'ScavPrototypeSexMod.Assets.Locale.Dialogue-zh-cn.json',
    'ScavPrototypeSexMod.Assets.Locale.dialogue-zh-cn.json'
)

for ($i = $mod.Resources.Count - 1; $i -ge 0; $i--) {
    $n = $mod.Resources[$i].Name
    if ($zhNames -contains $n) {
        $mod.Resources.RemoveAt($i)
        Write-Host ("移除 " + $n)
    }
}

function Add-Embedded([string]$name, [byte[]]$data) {
    $ms = New-Object System.IO.MemoryStream(,$data)
    $r = New-Object Mono.Cecil.EmbeddedResource($name, [Mono.Cecil.ManifestResourceAttributes]::Public, $ms)
    $mod.Resources.Add($r)
    Write-Host ("写入 " + $name + "  " + $data.Length + " 字节")
}

foreach ($n in $zhNames) {
    if ($n -match 'Dialogue') { Add-Embedded $n $zhDia } else { Add-Embedded $n $zhMain }
}

$tmp = $dll + '.new'
if (Test-Path $tmp) { Remove-Item $tmp -Force }
$asm.Write($tmp)
$asm.Dispose()
Move-Item $tmp $dll -Force

Write-Host ("完成：" + $dll + "  " + (Get-Item $dll).Length + " 字节")
