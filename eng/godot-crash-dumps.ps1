# Windows CI: a dump of Godot when it crashes under the tests, and its native stacks in the log. Godot once ended with
# 0xC06D007F (a system library's late import had no such function) before it wrote a line, so its exit code was all there
# was (run 53055114178, docs/ci-flakes.md).
# Usage: eng/godot-crash-dumps.ps1 -Keep <folder>   Windows Error Reporting writes a dump there when Godot crashes
#        eng/godot-crash-dumps.ps1 -Read <folder>   prints the exception and the stacks of each dump there
param([string] $Keep, [string] $Read)
$ErrorActionPreference = 'Stop'

if ($Keep) {
    $folder = (New-Item -ItemType Directory -Force $Keep).FullName
    $godot = (Get-Content "$PSScriptRoot\..\.work\godot\.executable").Trim()
    $key = "HKLM:\SOFTWARE\Microsoft\Windows\Windows Error Reporting\LocalDumps\$godot"
    New-Item $key -Force | Out-Null
    Set-ItemProperty $key DumpFolder $folder
    Set-ItemProperty $key DumpType 1 -Type DWord # a minidump: stacks and modules
    Set-ItemProperty $key DumpCount 3 -Type DWord
    "A crash of $godot leaves a dump in $folder"
}

if ($Read) {
    $cdb = "${env:ProgramFiles(x86)}\Windows Kits\10\Debuggers\x64\cdb.exe"
    $symbols = "srv*$([IO.Path]::GetTempPath())symbols*https://msdl.microsoft.com/download/symbols"
    foreach ($dump in Get-ChildItem $Read -Filter *.dmp) {
        "::group::Native stacks in $($dump.Name)"
        if (Test-Path $cdb) {
            & $cdb -y $symbols -z $dump.FullName -c '.exr -1; .ecxr; k 60; ~*k 30; lm; q' | Tee-Object "$($dump.FullName).native.txt"
        } else {
            "No cdb on this machine: $($dump.FullName)"
        }
        '::endgroup::'
    }
}
