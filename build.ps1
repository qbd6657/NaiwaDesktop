param([string]$OutputPath = (Join-Path $PSScriptRoot '奶蛙-定制版.exe'))
$ErrorActionPreference = 'Stop'
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$references = @('System.dll', 'System.Core.dll', 'System.Xaml.dll', 'System.Runtime.Serialization.dll', 'System.Windows.Forms.dll', 'System.Drawing.dll', 'System.IO.Compression.dll') | ForEach-Object { '/reference:' + (Join-Path $framework $_) }
$references += @('PresentationFramework.dll', 'PresentationCore.dll', 'WindowsBase.dll') | ForEach-Object { '/reference:' + (Join-Path $framework ('WPF\' + $_)) }
$nativeResources = foreach ($arch in @('win-x64', 'win-x86')) {
    foreach ($name in @('libsharpyuv.dll', 'libwebp.dll', 'libwebpdemux.dll')) {
        "/resource:$PSScriptRoot\native\$arch\$name,NaiwaCustom.native.$arch.$name"
    }
}
& (Join-Path $framework 'csc.exe') /nologo /target:winexe /platform:anycpu /optimize+ /utf8output "/win32icon:$PSScriptRoot\assets\icon.ico" "/resource:$PSScriptRoot\assets\icon.ico,NaiwaCustom.icon.ico" "/win32manifest:$PSScriptRoot\app.manifest" @references @nativeResources "/resource:$PSScriptRoot\assets\idle.png,NaiwaCustom.idle.png" "/resource:$PSScriptRoot\assets\laugh-lossless.webp,NaiwaCustom.laugh.webp" "/resource:$PSScriptRoot\assets\laugh-hd.wav,NaiwaCustom.laugh.wav" "/resource:$PSScriptRoot\assets\walk.rig,NaiwaCustom.walk.rig" "/out:$OutputPath" (Join-Path $PSScriptRoot 'WebPAnimation.cs') (Join-Path $PSScriptRoot 'NaiwaDesktop.cs') (Join-Path $PSScriptRoot 'PcmAudio.cs') (Join-Path $PSScriptRoot 'FissionEffect.cs') (Join-Path $PSScriptRoot 'NativeFission.cs') (Join-Path $PSScriptRoot 'RigWalking.cs') (Join-Path $PSScriptRoot 'Interactions.cs')
if ($LASTEXITCODE -ne 0) { throw '编译失败' }
Write-Output $OutputPath
