param(
    [string]$UnityEditor = 'D:\Games\6000.5.8f1\Editor\Unity.exe'
)

$ErrorActionPreference = 'Stop'
$project = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
if (-not (Test-Path -LiteralPath $UnityEditor -PathType Leaf)) {
    throw "Unity Editor not found: $UnityEditor"
}

# Unity 6000.5.8f1 can crash while warming shaders with the default D3D12 backend.
Start-Process -FilePath $UnityEditor -ArgumentList @('-projectPath', ('"' + $project + '"'), '-force-d3d11')
