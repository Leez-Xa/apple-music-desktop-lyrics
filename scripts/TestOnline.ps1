$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$folder = Join-Path $root ('work\online-tests-' + (Get-Date -Format 'yyyyMMdd-HHmmss-fff'))
$null = New-Item -ItemType Directory -Path $folder
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$exe = Join-Path $folder 'OnlineTests.exe'
$wpf = Join-Path $framework 'WPF'
& (Join-Path $framework 'csc.exe') /nologo /target:exe /platform:x64 /utf8output ('/reference:' + (Join-Path $framework 'System.Net.Http.dll')) ('/reference:' + (Join-Path $framework 'System.Web.Extensions.dll')) ('/reference:' + (Join-Path $framework 'System.Xml.dll')) ('/reference:' + (Join-Path $framework 'System.Xaml.dll')) ('/reference:' + (Join-Path $wpf 'WindowsBase.dll')) ('/reference:' + (Join-Path $wpf 'PresentationCore.dll')) ('/reference:' + (Join-Path $wpf 'PresentationFramework.dll')) ('/out:' + $exe) (Join-Path $root 'src\Contracts.cs') (Join-Path $root 'src\LyricsUiContracts.cs') (Join-Path $root 'src\LyricsLayout.cs') (Join-Path $root 'src\Lyrics.cs') (Join-Path $root 'src\KrcParser.cs') (Join-Path $root 'src\WordLyricsParsers.cs') (Join-Path $root 'src\LyricsTrackResolver.cs') (Join-Path $root 'src\AppleMusicCacheLyricsProvider.cs') (Join-Path $root 'src\LyricsRetimer.cs') (Join-Path $root 'src\LrclibLyrics.cs') (Join-Path $root 'src\KugouLyricsProvider.cs') (Join-Path $root 'src\AmllTtmlLyricsProvider.cs') (Join-Path $root 'src\MultiSourceLyricsProvider.cs') (Join-Path $root 'tests\OnlineTests.cs')
if ($LASTEXITCODE -ne 0) { throw 'Online provider test compilation failed.' }
$log = & $exe
$code = $LASTEXITCODE
$log | Set-Content -LiteralPath (Join-Path $folder 'online-tests.txt') -Encoding UTF8
$log | Write-Output
Write-Output ('ONLINE_TEST_OUTPUT=' + $folder)
if ($code -ne 0) { throw 'Online provider tests failed.' }
