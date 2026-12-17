# Tsumugi FBX IO (Blender add-on) tests - BA1
#   1. synthetic : build an armature + skinned mesh + action in Blender, export with the add-on,
#                  read the files with the engine's FBX importer (FbxCheck) and compare skinned vertices
#   BA3 import   : import the synthetic files with the add-on (model + 3 clips + a 30 fps scene), export again, compare
#   HB1 hair     : make hair bones from a synthetic hair mesh (strips / curl / split strand / tiny piece), check chains
#   HB3 hair     : face marks (connected hair), UV root (hair cards), Curves / Curve objects (bones only)
#   HB2 hair     : weights / reweight / remove / check; export and compare the engine's skinning (FbxCheck expect)
#   TX textures  : textures of the model (file / packed / made in Blender / gone / tif / missing), check + fixes,
#                  COPY (<Base>_Textures, relative paths, still found after moving the folder) / EMBED, import back (+ .material.json)
#   TS3 toon     : Toon Parts on a synthetic character (slots / Auto Hair / candidates / Select Face / Pick Skin + Auto Skin / Assign /
#                  Outline Width / Check), export, read the parts and vertex color A with the engine (FbxCheck parts)
#   TS6 face     : Bake Face Shadow on a synthetic head ball (the map against the formula, symmetry, the PNG)
#   ST2 lod      : Make LODs / Check LODs on synthetic meshes, export, read the LODs with the engine (FbxCheck lod)
#   ST4 stage    : Split into Chunks / LODs + skirts (no rays through the seams) / Collision / Check / Export Stage on a synthetic terrain,
#                  read the chunks, their LODs and Terrain_COL with the engine (FbxCheck lod)
#   2. roundtrip : import an existing .mod.fbx / .anm.fbx with the add-on, export again, compare with the original
#                  (default: the Girl sample in Package/Project/SampleProject, which is not in git; skipped if missing)
# Needs: Blender 5.x, the Release editor build (FbxCheck references its GameEngine.Runtime.dll), dotnet SDK.
#   powershell -ExecutionPolicy Bypass -File Tools\Blender\tests\run_tests.ps1
param(
    [string]$Blender = "C:\Program Files\Blender Foundation\Blender 5.3\blender.exe",
    [string]$Out = (Join-Path $env:TEMP "tsumugi_fbx_io_tests"),
    [string]$RoundTripDir = (Join-Path $PSScriptRoot "..\..\..\Package\Project\SampleProject\Assets\Models\fbx\sampleGirl"),
    [string]$RoundTripBase = "Girl",
    [string]$RoundTripAnm = "Girl.anm.fbx"
)
$ErrorActionPreference = "Stop"
$failed = 0

$check = Join-Path $PSScriptRoot "FbxCheck"
& dotnet build $check -c Release -nologo -v q | Out-Null
if ($LASTEXITCODE -ne 0) { throw "FbxCheck build failed" }
$checkDll = Join-Path $check "bin\Release\net9.0-windows\FbxCheck.dll"

function Invoke-Blender([string]$script, [string[]]$scriptArgs) {
    $log = & $Blender -b --factory-startup -P (Join-Path $PSScriptRoot $script) -- @scriptArgs 2>&1 | Out-String
    $line = ($log -split "`n" | Where-Object { $_ -match "BLENDER_TEST" } | Select-Object -Last 1)
    Write-Host "  blender : $line"
    if ($line -notmatch "BLENDER_TEST PASS") { Write-Host $log; return $false }
    return $true
}

# 1. synthetic
Write-Host "== synthetic"
$synth = Join-Path $Out "synth"
if (Test-Path $synth) { Remove-Item -Recurse -Force $synth }
if (-not (Invoke-Blender "export_synthetic.py" @($synth))) { $failed++ }
# BA2 : one expected_<clip>.json per clip (WaveMid = part of Wave, Bend = another action, Wave = whole action)
foreach ($clip in @("WaveMid", "Bend", "Wave")) {
    Write-Host "  -- clip $clip"
    & dotnet $checkDll expect $synth Synth "Synth_$clip.anm.fbx" (Join-Path $synth "expected_$clip.json")
    if ($LASTEXITCODE -ne 0) { $failed++ }
}

# BA3 : import the synthetic files with the add-on, export again, compare with the originals
Write-Host "== import (synthetic)"
$imp = Join-Path $Out "import"
if (Test-Path $imp) { Remove-Item -Recurse -Force $imp }
if (-not (Invoke-Blender "import_synthetic.py" @($synth, $imp))) { $failed++ }
foreach ($clip in @("WaveMid", "Bend", "Wave")) {
    Write-Host "  -- clip $clip"
    & dotnet $checkDll compare $synth Synth "Synth_$clip.anm.fbx" $imp Synth "Synth_$clip.anm.fbx" 0 0.125 0.25 0.375 0.5
    if ($LASTEXITCODE -ne 0) { $failed++ }
}
# 24 fps file imported into a 30 fps scene: same length in seconds; compare at times on both grids
Write-Host "  -- clip Wave30 (24 fps -> 30 fps)"
& dotnet $checkDll compare $synth Synth Synth_Wave.anm.fbx $imp Synth Synth_Wave30.anm.fbx 0 0.5 1.0
if ($LASTEXITCODE -ne 0) { $failed++ }

# HB1 : hair bones (Blender only)
Write-Host "== hair bones (synthetic)"
if (-not (Invoke-Blender "hair_synthetic.py" @())) { $failed++ }
# HB3 : face marks on connected hair, UV root, hair curves / curves
Write-Host "== hair bones (inputs)"
if (-not (Invoke-Blender "hair_inputs.py" @())) { $failed++ }
# HB2 : export the hair with its bones and weights, bend it, compare the engine's skinning with Blender
Write-Host "== hair bones (export, engine skinning)"
$hair = Join-Path $Out "hair"
if (Test-Path $hair) { Remove-Item -Recurse -Force $hair }
if (-not (Invoke-Blender "hair_export.py" @($hair))) { $failed++ }
& dotnet $checkDll expect $hair HairTest HairTest_Sway.anm.fbx (Join-Path $hair "expected_Sway.json")
if ($LASTEXITCODE -ne 0) { $failed++ }

# TX : textures
Write-Host "== textures (synthetic)"
$tx = Join-Path $Out "textures"
if (Test-Path $tx) { Remove-Item -Recurse -Force $tx }
if (-not (Invoke-Blender "texture_synthetic.py" @($tx))) { $failed++ }
# move the exported folder: the engine must find the textures by the relative path (the absolute one no longer exists)
$moved = Join-Path $tx "copy_moved"
Move-Item (Join-Path $tx "copy") $moved
& dotnet $checkDll textures (Join-Path $moved "Synth.mod.fbx") (Join-Path $moved "expected_copy.json")
if ($LASTEXITCODE -ne 0) { $failed++ }
& dotnet $checkDll textures (Join-Path $tx "embed\Synth.mod.fbx") (Join-Path $tx "embed\expected_embed.json")
if ($LASTEXITCODE -ne 0) { $failed++ }

# TS3 : Toon Parts
Write-Host "== toon parts (synthetic)"
$toon = Join-Path $Out "toon"
if (Test-Path $toon) { Remove-Item -Recurse -Force $toon }
if (-not (Invoke-Blender "toon_synthetic.py" @($toon))) { $failed++ }
& dotnet $checkDll parts (Join-Path $toon "ToonTest.mod.fbx") (Join-Path $toon "expected_parts.json")
if ($LASTEXITCODE -ne 0) { $failed++ }

# TS6 : Bake Face Shadow
Write-Host "== face shadow (synthetic)"
$face = Join-Path $Out "face"
if (Test-Path $face) { Remove-Item -Recurse -Force $face }
if (-not (Invoke-Blender "toon_face_bake.py" @($face))) { $failed++ }

# ST2 : Mesh LOD
Write-Host "== mesh lod (synthetic)"
$lod = Join-Path $Out "lod"
if (Test-Path $lod) { Remove-Item -Recurse -Force $lod }
if (-not (Invoke-Blender "lod_synthetic.py" @($lod))) { $failed++ }
& dotnet $checkDll lod (Join-Path $lod "LodTest.mod.fbx") (Join-Path $lod "expected_lod.json")
if ($LASTEXITCODE -ne 0) { $failed++ }

# ST4 : Stage
Write-Host "== stage (synthetic)"
$stage = Join-Path $Out "stage"
if (Test-Path $stage) { Remove-Item -Recurse -Force $stage }
if (-not (Invoke-Blender "stage_synthetic.py" @($stage))) { $failed++ }
& dotnet $checkDll lod (Join-Path $stage "Terrain.mod.fbx") (Join-Path $stage "expected_stage.json")
if ($LASTEXITCODE -ne 0) { $failed++ }

# 2. roundtrip
Write-Host "== roundtrip ($RoundTripBase)"
$mod = Join-Path $RoundTripDir "$RoundTripBase.mod.fbx"
$anm = Join-Path $RoundTripDir $RoundTripAnm
if ((Test-Path $mod) -and (Test-Path $anm)) {
    $rt = Join-Path $Out "roundtrip"
    if (Test-Path $rt) { Remove-Item -Recurse -Force $rt }
    if (-not (Invoke-Blender "roundtrip.py" @($mod, $anm, $rt, $RoundTripBase, "RT"))) { $failed++ }
    & dotnet $checkDll compare $RoundTripDir $RoundTripBase $RoundTripAnm $rt $RoundTripBase "$($RoundTripBase)_RT.anm.fbx" 0 0.25 0.5 0.75 1.0
    if ($LASTEXITCODE -ne 0) { $failed++ }
} else {
    Write-Host "  skipped (not found: $mod)"
}

if ($failed -eq 0) { Write-Host "ALL PASS" } else { Write-Host "$failed FAILED"; exit 1 }
