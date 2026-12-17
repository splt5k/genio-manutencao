# Gênio da Manutenção: gera a pasta final em release\GenioManutencao
# Uso:  .\build.ps1 -AgyPath C:\caminho\agy.exe   -> UM único .exe (~150 MB) com o motor (agy) embutido
#       .\build.ps1 -Leve -AgyPath ...            -> .exe menor + Dados\motor\agy.exe ao lado
#       .\build.ps1 -SemMotor                     -> só o .exe, sem motor (é o que o release do GitHub publica)
# Sem -AgyPath, procura o agy instalado em %LOCALAPPDATA%\agy\bin\agy.exe.
# Obs.: o antivírus examina o .exe inteiro na 1ª abertura em cada PC; o modo -Leve abre mais rápido nessa 1ª vez.
param([string]$AgyPath = "", [switch]$Leve, [switch]$SemMotor)
$root = $PSScriptRoot
$proj = Join-Path $root "app\Genio.csproj"
$out  = Join-Path $root "release\GenioManutencao"
$motorDir = Join-Path $root "app\motor"

if (-not $SemMotor) {
    if (-not $AgyPath) {
        $cand = Join-Path $env:LOCALAPPDATA "agy\bin\agy.exe"
        if (Test-Path $cand) { $AgyPath = $cand }
    }
    if (-not $AgyPath -or -not (Test-Path $AgyPath)) { Write-Host "agy.exe nao encontrado. Use -AgyPath ou -SemMotor." -ForegroundColor Red; exit 1 }
}

Write-Host "== Genio da Manutencao ==" -ForegroundColor Yellow
if (-not $SemMotor) { Write-Host ("Motor: {0} ({1} MB)" -f $AgyPath, [math]::Round((Get-Item $AgyPath).Length/1MB)) }

$env:DOTNET_CLI_UI_LANGUAGE = "en"
if ($Leve -or $SemMotor) {
    if (Test-Path $motorDir) { Remove-Item $motorDir -Recurse -Force }   # nada de motor embutido
} else {
    & dotnet run --project (Join-Path $root "tools\Pack\Pack.csproj") -c Release -v q -- $AgyPath $motorDir
    if ($LASTEXITCODE -ne 0) { Write-Host "Falha ao comprimir o motor." -ForegroundColor Red; exit 1 }
}

# Modelo de voz (Whisper small quantizado, ~181 MB): embutido no .exe para o ditado funcionar offline e portatil.
$vozModelo = Join-Path $root "app\voz\modelo.bin"
$vozSha = "ae85e4a935d7a567bd102fe55afc16bb595bdb618e11b2fc7591bc08120411bb"
if (-not (Test-Path $vozModelo) -or (Get-FileHash $vozModelo -Algorithm SHA256).Hash.ToLower() -ne $vozSha) {
    Write-Host "Baixando o modelo de voz (181 MB, 1 vez)..." -ForegroundColor Cyan
    New-Item -ItemType Directory (Split-Path $vozModelo) -Force | Out-Null
    & curl.exe -L -s -o $vozModelo "https://huggingface.co/ggerganov/whisper.cpp/resolve/main/ggml-small-q5_1.bin"
    if ((Get-FileHash $vozModelo -Algorithm SHA256).Hash.ToLower() -ne $vozSha) { Remove-Item $vozModelo -Force; Write-Host "Modelo de voz com hash diferente do esperado." -ForegroundColor Red; exit 1 }
}
if (Test-Path $out) { Remove-Item $out -Recurse -Force }
& dotnet publish $proj -c Release -r win-x64 --self-contained true -o $out --nologo -v minimal
if ($LASTEXITCODE -ne 0) { Write-Host "Falha no publish." -ForegroundColor Red; exit 1 }
Get-ChildItem $out -Filter *.pdb -ErrorAction SilentlyContinue | Remove-Item -Force

if ($Leve) {
    $dst = Join-Path $out "Dados\motor"
    New-Item -ItemType Directory $dst -Force | Out-Null
    Copy-Item $AgyPath (Join-Path $dst "agy.exe") -Force
}

$exe = Join-Path $out "GenioManutencao.exe"
Write-Host ""
Write-Host ("Pronto: {0} ({1} MB)" -f $exe, [math]::Round((Get-Item $exe).Length/1MB)) -ForegroundColor Green
if ($SemMotor) { Write-Host "Coloque o agy.exe em Dados\motor\ (ou ao lado do .exe) antes de usar." }
elseif ($Leve) { Write-Host "Copie o .exe E a pasta Dados\ para o pendrive." }
else { Write-Host "Copie SOMENTE o .exe para uma pasta do pendrive e de dois cliques." }
