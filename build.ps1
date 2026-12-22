# Genio da Manutencao: gera a pasta 100% portable self-contained em release\GenioManutencao
# Uso:  .\build.ps1 -AgyPath C:\caminho\agy.exe   -> pasta portable win-x64 com motor, voz e auxiliar elevado
#       .\build.ps1 -SemMotor                     -> pasta portable sem motor/agy.exe
# Sem -AgyPath, procura o agy instalado em %LOCALAPPDATA%\agy\bin\agy.exe.
param([string]$AgyPath = "", [switch]$SemMotor, [switch]$SemZip)
$root = $PSScriptRoot
$proj = Join-Path $root "app\Genio.csproj"
$helperProj = Join-Path $root "app\Helper\GenioHelper.csproj"
$launcherSrc = Join-Path $root "tools\Launcher\Launcher.cs"
$iconPath = Join-Path $root "app\Assets\app.ico"
$manifestPath = Join-Path $root "app\app.manifest"
$csc = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$out  = Join-Path $root "release\GenioManutencao"
$appOut = Join-Path $out "app"
$zip  = Join-Path $root "release\GenioManutencao-win-x64.zip"
$zipSha = "$zip.sha256"

if (-not (Test-Path $csc)) {
    Write-Host "csc.exe nao encontrado em $csc." -ForegroundColor Red
    exit 1
}

if (-not $SemMotor) {
    if (-not $AgyPath) {
        $cand = Join-Path $env:LOCALAPPDATA "agy\bin\agy.exe"
        if (Test-Path $cand) { $AgyPath = $cand }
    }
    if (-not $AgyPath -or -not (Test-Path $AgyPath)) {
        Write-Host "agy.exe nao encontrado. Use -AgyPath ou -SemMotor." -ForegroundColor Red
        exit 1
    }
}

$version = ([xml](Get-Content $proj -Raw)).SelectSingleNode("//Version").InnerText.Trim()
Write-Host "== Genio da Manutencao $version (Portable) ==" -ForegroundColor Yellow
if (-not $SemMotor) { Write-Host ("Motor: {0} ({1} MB)" -f $AgyPath, [math]::Round((Get-Item $AgyPath).Length / 1MB, 1)) }

$env:DOTNET_CLI_UI_LANGUAGE = "en"

# Modelo de voz (Whisper small quantizado, ~181 MB)
$vozModelo = Join-Path $root "app\voz\modelo.bin"
$vozSha = "ae85e4a935d7a567bd102fe55afc16bb595bdb618e11b2fc7591bc08120411bb"
if (-not (Test-Path $vozModelo) -or (Get-FileHash $vozModelo -Algorithm SHA256).Hash.ToLower() -ne $vozSha) {
    Write-Host "Baixando o modelo de voz (181 MB, 1 vez)..." -ForegroundColor Cyan
    New-Item -ItemType Directory (Split-Path $vozModelo) -Force | Out-Null
    & curl.exe -L -sS --fail -o $vozModelo "https://huggingface.co/ggerganov/whisper.cpp/resolve/main/ggml-small-q5_1.bin"
    if ($LASTEXITCODE -ne 0 -or (Get-FileHash $vozModelo -Algorithm SHA256).Hash.ToLower() -ne $vozSha) {
        Remove-Item $vozModelo -Force -ErrorAction SilentlyContinue
        Write-Host "Modelo de voz indisponivel ou com hash diferente do esperado." -ForegroundColor Red
        exit 1
    }
}

if (Test-Path $out) { Remove-Item $out -Recurse -Force }
New-Item -ItemType Directory $appOut -Force | Out-Null

# 1. Publica o auxiliar elevado (GenioHelper.exe) em staging para calcular SHA-256 antes do build principal
$helperStage = Join-Path $root "release\_helper_stage"
if (Test-Path $helperStage) { Remove-Item $helperStage -Recurse -Force }
Write-Host "Publicando GenioHelper (self-contained win-x64)..." -ForegroundColor Cyan
& dotnet publish $helperProj -c Release -r win-x64 --self-contained true -o $helperStage --nologo -v minimal
if ($LASTEXITCODE -ne 0) { Write-Host "Falha no publish do GenioHelper." -ForegroundColor Red; exit 1 }

$helperExe = Join-Path $helperStage "GenioHelper.exe"
$helperSha = (Get-FileHash $helperExe -Algorithm SHA256).Hash.ToLower()
Write-Host ("GenioHelper SHA-256: {0}" -f $helperSha) -ForegroundColor DarkCyan

# 2. Publica o app principal (sem single-file, self-contained win-x64) em app\ com o hash do auxiliar embutido
Write-Host "Publicando GenioManutencao (self-contained win-x64, sem single-file) em app\..." -ForegroundColor Cyan
& dotnet publish $proj -c Release -r win-x64 --self-contained true "-p:HelperSha256=$helperSha" -o $appOut --nologo -v minimal
if ($LASTEXITCODE -ne 0) { Write-Host "Falha no publish do GenioManutencao." -ForegroundColor Red; exit 1 }

# 3. Copia os artefatos proprios do GenioHelper para app\ (sem sobrescrever runtime compartilhado)
Get-ChildItem $helperStage -Filter "GenioHelper.*" | ForEach-Object {
    Copy-Item $_.FullName (Join-Path $appOut $_.Name) -Force
}
Remove-Item $helperStage -Recurse -Force -ErrorAction SilentlyContinue

# 4. Remove simbolos .pdb recursivamente em app\
Get-ChildItem $appOut -Filter *.pdb -Recurse -ErrorAction SilentlyContinue | Remove-Item -Force

# 5. Compila o inicializador nativo (raiz limpa: apenas GenioManutencao.exe na raiz)
$launcherOut = Join-Path $out "GenioManutencao.exe"
Write-Host "Compilando launcher nativo (GenioManutencao.exe)..." -ForegroundColor Cyan
$verSrc = Join-Path $root "release\_launcher_version.cs"
@"
[assembly: System.Reflection.AssemblyVersion("$version.0")]
[assembly: System.Reflection.AssemblyFileVersion("$version.0")]
"@ | Out-File -Encoding ascii $verSrc
& $csc /nologo /target:winexe /optimize+ /platform:x64 /codepage:65001 "/win32icon:$iconPath" "/win32manifest:$manifestPath" "/out:$launcherOut" "$launcherSrc" "$verSrc"
Remove-Item $verSrc -Force -ErrorAction SilentlyContinue
if ($LASTEXITCODE -ne 0 -or -not (Test-Path $launcherOut)) {
    Write-Host "Falha ao compilar o launcher nativo." -ForegroundColor Red
    exit 1
}

# 6. Copia o modelo de voz para .\voz\modelo.bin (evita extracao em %TEMP%)
$vozOut = Join-Path $out "voz"
New-Item -ItemType Directory $vozOut -Force | Out-Null
Copy-Item $vozModelo (Join-Path $vozOut "modelo.bin") -Force

# 7. Copia o motor agy.exe para .\motor\agy.exe
if (-not $SemMotor) {
    $motorOut = Join-Path $out "motor"
    New-Item -ItemType Directory $motorOut -Force | Out-Null
    Copy-Item $AgyPath (Join-Path $motorOut "agy.exe") -Force
}

$rootFiles = @(Get-ChildItem $out -File)
$rootDirs = @(Get-ChildItem $out -Directory | ForEach-Object { $_.Name })
Write-Host ""
Write-Host ("Pronto: {0}" -f $out) -ForegroundColor Green
Write-Host ("  Arquivos na raiz: {0} ({1})" -f $rootFiles.Count, (($rootFiles | ForEach-Object { $_.Name }) -join ", "))
Write-Host ("  Subpastas na raiz: {0}" -f ($rootDirs -join ", "))
Write-Host ("  Auxiliar elevado: {0} (SHA-256: {1})" -f (Join-Path $appOut "GenioHelper.exe"), $helperSha)

if ($rootFiles.Count -ne 1 -or $rootFiles[0].Name -ne "GenioManutencao.exe") {
    Write-Host "AVISO: a raiz deve conter apenas GenioManutencao.exe." -ForegroundColor Yellow
}

# 8. Gera pacote ZIP e SHA-256
if (-not $SemZip) {
    Write-Host "Gerando pacote ZIP e SHA-256..." -ForegroundColor Cyan
    if (Test-Path $zip) { Remove-Item $zip -Force }
    if (Test-Path $zipSha) { Remove-Item $zipSha -Force }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [System.IO.Compression.ZipFile]::CreateFromDirectory($out, $zip, [System.IO.Compression.CompressionLevel]::Optimal, $true)
    $zHash = (Get-FileHash $zip -Algorithm SHA256).Hash.ToLower()
    "$zHash  GenioManutencao-win-x64.zip" | Out-File -Encoding ascii -NoNewline $zipSha
    $zipMb = [math]::Round((Get-Item $zip).Length / 1MB, 1)
    Write-Host ("ZIP: {0} ({1} MB)" -f $zip, $zipMb) -ForegroundColor Green
    Write-Host ("SHA-256: {0}" -f $zHash) -ForegroundColor Green
}

