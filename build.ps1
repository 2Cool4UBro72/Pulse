# Compile Pulse.exe avec le compilateur fourni par Windows (aucune installation).
$ErrorActionPreference = 'Stop'
$src = Join-Path $PSScriptRoot 'src'
$ico = Join-Path $src 'Pulse.ico'

if (-not (Test-Path $ico)) {
    Add-Type -AssemblyName System.Drawing
    $pngs = foreach ($s in 16, 32, 48, 256) {
        $bmp = New-Object Drawing.Bitmap $s, $s
        $g = [Drawing.Graphics]::FromImage($bmp); $g.SmoothingMode = 'AntiAlias'
        $r = [single]($s * 0.44); $e = [single]($s - $r - 0.5)
        $path = New-Object Drawing.Drawing2D.GraphicsPath
        $path.AddArc(0, 0, $r, $r, 180, 90); $path.AddArc($e, 0, $r, $r, 270, 90)
        $path.AddArc($e, $e, $r, $r, 0, 90); $path.AddArc(0, $e, $r, $r, 90, 90); $path.CloseFigure()
        $g.FillPath((New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(19, 22, 29))), $path)
        $pen = New-Object Drawing.Pen ([Drawing.Color]::FromArgb(200, 255, 77)), ([single]($s * 0.09))
        $pen.LineJoin = 'Round'; $pen.StartCap = 'Round'; $pen.EndCap = 'Round'
        $pts = foreach ($p in @(.14, .5), @(.32, .5), @(.43, .22), @(.58, .78), @(.69, .5), @(.86, .5)) { New-Object Drawing.PointF ([single]($p[0] * $s)), ([single]($p[1] * $s)) }
        $g.DrawLines($pen, [Drawing.PointF[]]$pts); $g.Dispose()
        $ms = New-Object IO.MemoryStream; $bmp.Save($ms, [Drawing.Imaging.ImageFormat]::Png)
        [pscustomobject]@{ Size = $s; Data = $ms.ToArray() }
    }
    $w = New-Object IO.BinaryWriter ([IO.File]::Create($ico))
    $w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$pngs.Count); $off = 6 + 16 * $pngs.Count
    foreach ($p in $pngs) {
        $d = [byte]($p.Size % 256); $w.Write($d); $w.Write($d); $w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]32)
        $w.Write([uint32]$p.Data.Length); $w.Write([uint32]$off); $off += $p.Data.Length
    }
    foreach ($p in $pngs) { $w.Write([byte[]]$p.Data) }
    $w.Close()
}

$fw = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
& "$fw\csc.exe" /nologo /target:winexe /platform:x64 /optimize+ /codepage:65001 "/out:$PSScriptRoot\Pulse.exe" `
    "/win32icon:$ico" "/win32manifest:$src\app.manifest" "/resource:$src\Main.xaml,Main.xaml" "/resource:$ico,Pulse.ico" `
    "/lib:$fw\WPF" /r:WindowsBase.dll /r:PresentationCore.dll /r:PresentationFramework.dll "/r:$fw\System.Xaml.dll" `
    "$src\App.cs" "$src\Controls.cs" "$src\Sampler.cs"
if ($LASTEXITCODE -ne 0) { throw "Echec de la compilation" }
Write-Host "OK : $PSScriptRoot\Pulse.exe"
