<#
.SYNOPSIS
Downloads the models WebRTCMaxWav2Lip runs on into the folders it looks in.

.DESCRIPTION
Gets the voice (the sherpa-onnx Piper voice ryan-high, about 130 MB), the speech
recognition (Parakeet TDT 0.6B v2, int8, about 630 MB) and the LLM (Llama 3.2 3B
Instruct, Q4_K_M, about 1.9 GB), and skips any that are already there. Each download
goes to a .partial file first, so a broken one is never taken for a whole one.

Wav2Lip's model and the persona photo can't be fetched by a script: it checks for them
and says where to get them and where they go.

.PARAMETER Root
The models' root folder. Default C:\tools, where the demo looks without environment
variables. For Docker, it's the folder compose.yaml mounts at /models (MAX_MODELS_ROOT).

.EXAMPLE
.\download-models.ps1

.EXAMPLE
.\download-models.ps1 -Root D:\models -WhatIf
#>
[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [string]$Root = 'C:\tools'
)

$ErrorActionPreference = 'Stop'
# Invoke-WebRequest is many times slower while it draws its progress bar.
$ProgressPreference = 'SilentlyContinue'

$sherpaReleases = 'https://github.com/k2-fsa/sherpa-onnx/releases/download'
$voice = 'vits-piper-en_US-ryan-high'
$recogniser = 'sherpa-onnx-nemo-parakeet-tdt-0.6b-v2-int8'
$llm = 'Llama-3.2-3B-Instruct-Q4_K_M.gguf'
$llmUrl = "https://huggingface.co/bartowski/Llama-3.2-3B-Instruct-GGUF/resolve/main/$llm"

$ttsDir = Join-Path $Root 'sherpa-tts'
$sttDir = Join-Path $Root 'sherpa-stt'
$llmDir = Join-Path $Root 'llm'
$wav2lipDir = Join-Path $Root 'wav2lip'

$stillNeeded = @()

# Downloads $Url to $Path, by way of $Path.partial.
function Save-Download([string]$Url, [string]$Path) {
    $partial = "$Path.partial"
    Invoke-WebRequest -Uri $Url -OutFile $partial -UseBasicParsing
    Move-Item -Force $partial $Path
}

# Downloads a model archive from sherpa-onnx's releases and unpacks it into $Dir.
function Save-SherpaModel([string]$Tag, [string]$Name, [string]$Dir) {
    New-Item -ItemType Directory -Force $Dir | Out-Null
    $archive = Join-Path $Dir "$Name.tar.bz2"
    Save-Download "$sherpaReleases/$Tag/$Name.tar.bz2" $archive
    tar -xjf $archive -C $Dir
    if ($LASTEXITCODE -ne 0) {
        throw "tar couldn't unpack $archive."
    }
    Remove-Item $archive
}

# 1. The voice. The demo looks for this one by name (SHERPA_MODEL_DIR picks another).
if (Test-Path (Join-Path $ttsDir $voice)) {
    Write-Host "Voice: already in $(Join-Path $ttsDir $voice)."
}
elseif ($PSCmdlet.ShouldProcess((Join-Path $ttsDir $voice), 'Download the voice')) {
    Save-SherpaModel 'tts-models' $voice $ttsDir
    Write-Host "Voice: downloaded to $(Join-Path $ttsDir $voice)."
}

# 2. The speech recognition. The demo takes the first folder with an encoder in it.
$existingRecogniser = $null
if (Test-Path $sttDir) {
    $existingRecogniser = Get-ChildItem -Directory $sttDir |
        Where-Object { Get-ChildItem $_.FullName -Filter '*encoder*.onnx' } |
        Select-Object -First 1
}
if ($existingRecogniser) {
    Write-Host "Speech recognition: already in $($existingRecogniser.FullName)."
}
elseif ($PSCmdlet.ShouldProcess((Join-Path $sttDir $recogniser), 'Download the speech recognition model')) {
    Save-SherpaModel 'asr-models' $recogniser $sttDir
    Write-Host "Speech recognition: downloaded to $(Join-Path $sttDir $recogniser)."
}

# 3. The LLM. The demo takes the first .gguf in the folder.
$existingLlm = $null
if (Test-Path $llmDir) {
    $existingLlm = Get-ChildItem $llmDir -Filter '*.gguf' | Sort-Object Name | Select-Object -First 1
}
if ($existingLlm) {
    Write-Host "LLM: already in $($existingLlm.FullName)."
}
elseif ($PSCmdlet.ShouldProcess((Join-Path $llmDir $llm), 'Download the LLM')) {
    New-Item -ItemType Directory -Force $llmDir | Out-Null
    Save-Download $llmUrl (Join-Path $llmDir $llm)
    Write-Host "LLM: downloaded to $(Join-Path $llmDir $llm)."
}

# 4. Wav2Lip's model, which is only on Google Drive.
$wav2lipModel = Join-Path $wav2lipDir (Join-Path 'wav2lip-onnx' (Join-Path 'checkpoints' 'wav2lip_gan.onnx'))
if (Test-Path $wav2lipModel) {
    Write-Host "Wav2Lip model: already in $wav2lipModel."
}
else {
    $stillNeeded += "Wav2Lip's model: download checkpoints.zip in a browser (https://github.com/instant-high/wav2lip-onnx links it) and put wav2lip_gan.onnx at $wav2lipModel."
}

# 5. The persona photo and its matte, which you supply.
$persona = 'persona.jpg', 'persona.png', 'persona.webp' |
    ForEach-Object { Join-Path $wav2lipDir $_ } |
    Where-Object { Test-Path $_ } |
    Select-Object -First 1
if ($persona) {
    Write-Host "Persona: $persona."
}
else {
    $stillNeeded += "A persona: a front-facing photo at $(Join-Path $wav2lipDir 'persona.jpg') (or .png or .webp). See the README's 'Changing the persona'."
}
if (-not (Test-Path (Join-Path $wav2lipDir 'persona_alpha.png'))) {
    $stillNeeded += "The persona's figure matte at $(Join-Path $wav2lipDir 'persona_alpha.png'). See the README's 'Changing the persona'."
}

if ($stillNeeded.Count -gt 0) {
    Write-Host ''
    Write-Host 'Still needed:'
    $stillNeeded | ForEach-Object { Write-Host "  - $_" }
}
