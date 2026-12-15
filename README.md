# Gênio da Manutenção

[![ci](https://github.com/splt5k/genio-manutencao/actions/workflows/ci.yml/badge.svg)](https://github.com/splt5k/genio-manutencao/actions/workflows/ci.yml)
[![release](https://img.shields.io/github/v/release/splt5k/genio-manutencao)](https://github.com/splt5k/genio-manutencao/releases)

Assistente de manutenção de PCs com IA, **portátil**: uma pasta no pendrive, um `.exe`, dois cliques. Abre uma janela própria com o **painel do computador em tempo real** e um **chat** em que o técnico descreve o problema e a IA diagnostica e repara a máquina do cliente.

Feito para técnicos que levam a ferramenta de PC em PC: cada computador tem o seu histórico, a sessão viaja junto com a pasta e nada é deixado no cliente ao sair.

> Windows 10/11 x64 · exige Administrador (UAC) · C# / .NET 10 / Avalonia

## Como funciona
- **Um executável, uma pasta.** Na primeira abertura o Gênio cria `Dados\` ao lado do `.exe`; tudo o que ele grava fica ali. Copie a pasta para outro pendrive ou PC e ela continua funcionando.
- **Abre rápido e mostra o que faz.** A janela aparece com uma tela de preparo (etapas e barra de progresso) antes de qualquer trabalho pesado. Na 1ª abertura de um arquivo novo em cada PC pode haver uma espera antes da janela: é o antivírus examinando o `.exe` inteiro. As aberturas seguintes levam ~0,2 s.
- **Um perfil por computador.** O ID do PC vem do UUID da placa-mãe (`PC_xxxxxxxx`). Levar a pasta para outra máquina mantém a sessão, mas cria um perfil novo e separado, sem misturar histórico.
- **Só age quando você pede.** Ao abrir, nada é executado sozinho. A IA investiga e altera o sistema apenas depois de um pedido no chat.

## Requisitos
- Windows 10/11 x64 e uma conta Google com acesso ao Gemini/Antigravity.
- **Nada para instalar:** o `.exe` já traz tudo dentro, inclusive o motor de IA (o **`agy`**, CLI do Google Antigravity/Gemini) e o runtime do .NET.
- Para compilar: .NET SDK 10 e o `agy.exe`.

## Baixar e usar
1. Em **[Releases](https://github.com/splt5k/genio-manutencao/releases)**, baixe `GenioManutencao-win-x64.zip` (o `.sha256` ao lado serve para conferir) e extraia numa pasta do pendrive.
2. Dê dois cliques no `.exe` e aceite o UAC. Na primeira vez ele prepara o motor (com barra de progresso) e cria a pasta `Dados\` ao lado.
3. **Primeira abertura:** clique em **Entrar com Google**. O navegador e uma janela de terminal abrem; conclua o login (o terminal pode pedir para escolher o plano: escolha e tecle Enter). Depois crie uma **senha mestra**, que protege a sessão no pendrive. Também é possível importar a sessão já existente no PC ou de um arquivo `.json`.
4. Descreva o problema ou use os atalhos (Diagnóstico geral, PC lento, Internet/Rede, Disco e SMART, Erros recentes, Segurança, Windows Update, Impressão).

No chat: **Enter** envia e **Shift+Enter** quebra a linha.

## A janela
- **Painel do PC (esquerda):** identificação do computador, **cota da conta** (percentual restante por semana e janela de 5 h, por grupo de modelos), desempenho ao vivo (CPU, memória, rede), **temperaturas** (placa de vídeo e discos sem instalar nada; CPU e placa-mãe só com o driver de sensores, quando ausente aparecem como "indisponível"), atenção (alertas e contador de erros clicáveis, com tela de detalhes e botão para a IA analisar), discos físicos (um por linha, com saúde e temperatura) e maiores consumidores (botão direito para **encerrar** um processo, com confirmação e proteção dos processos do sistema).
- **Conversa:** o chat com a IA, com as ações mostradas à medida que acontecem. Abaixo do campo de texto ficam as listas de **Modelo** e **Esforço**; trocar reinicia o motor mantendo a conversa. Cada mensagem tem **Copiar** (e **Editar** / **Lembrar** nas suas), e o botão **Exportar PDF** salva a conversa em `Dados\exportar\`.
- **Histórico deste PC:** lista de atendimentos (#1, #2…). Cada um abre com a conversa completa e a aba **Mudanças no PC** (o que a IA relatou ter alterado e como desfazer), pode ser exportado em PDF e **reaberto** com o contexto que a IA tinha. Fechar a janela pelo X **pausa** o atendimento; ao reabrir, a conversa continua de onde parou. **Encerrar atendimento** conclui o atual e abre um novo do zero.
- **Regras:** preferências permanentes do técnico (ex.: "instale sempre o driver oficial"). A IA propõe a regra quando você a corrige e você decide se guarda; valem para todos os PCs.
- **O que a IA está fazendo:** dentro de cada resposta, um painel ao vivo mostra o raciocínio resumido, o comando exato que ela executa e o resultado (concluído ou código de erro). Ao fim do turno ele recolhe em "Ver o que a IA fez". O botão **Parar** encerra o motor e tudo o que ele iniciou (Job Object do Windows), inclusive processos que se desligaram do pai.
- **Plano antes de agir:** antes de qualquer comando que altere o sistema, a IA escreve no chat uma lista numerada do que vai fazer.
- **Anexos:** botão 📎, Ctrl+V (imagem ou arquivos) ou arrastar para a janela. Os arquivos ficam em `Dados\pcs\<PC>\anexos\` e a IA os lê pelo caminho.
- **Cota da conta:** pílulas ao lado de Modelo e Esforço (Gemini e Claude/GPT), com a renovação ao passar o mouse.
- **Cartão do computador:** CPU (núcleos/threads e clock base), memória (módulos, tipo, velocidade e canal), placa-mãe com versão da BIOS e placa(s) de vídeo com memória. Só aparece o que o Windows informa.
- **Leitor de sensores:** quando CPU e placa-mãe aparecem como "indisponível", o botão **Instalar leitor de sensores** instala o driver PawnIO pelo winget (com confirmação).
- **Conta:** mostra a conta Google e o tipo de login, os limites, permite **alterar a senha mestra**, **sair da conta** (apaga o cofre e volta ao login, para entrar com outra) e **ver o plano** no terminal do `agy`, que é o único lugar onde ele aparece.

## Modos de atendimento
| Modo | Comportamento |
|---|---|
| **Rápido** | Executa o que você pedir, direto. |
| **Seguro** | A IA descreve o que pretende fazer e espera o seu "pode" no chat antes de qualquer alteração. É confirmação pela conversa, não um bloqueio técnico do motor. |
| **Completo** | Autoriza uma investigação ampla quando você pedir. |

## Reinício no meio do reparo
O Gênio guarda o horário do último boot. Se o Windows reiniciou **e** o atendimento estava aberto, ao reabrir ele mostra **"Reinicialização detectada — atendimento retomado"**, com **Continuar de onde paramos** e o histórico daquele PC: a IA lembra do que foi feito antes e confere se o reparo funcionou. Se o Gênio só foi fechado e reaberto no mesmo boot, o aviso é **"Atendimento em andamento retomado"** e a conversa anterior continua disponível. Reabrir sem reiniciar nunca é tratado como reinício.

## Segurança
- **Sessão criptografada:** `sessao.enc` usa AES-256-GCM com chave derivada da senha mestra (PBKDF2, 300 mil iterações). Sem a senha, não abre. Arquivo adulterado é rejeitado.
- **Senha lembrada por PC:** `unlock.dpapi` guarda a chave protegida pelo DPAPI do usuário atual, presa àquele computador, e expira em 24 h. Em outro PC, a senha é pedida de novo.
- **Nada fica no cliente:** a credencial é gravada no Credential Manager só durante o uso e removida ao sair (inclusive sobras de uma queda). Uma credencial que já existia no PC e não é do Gênio **nunca** é sobrescrita nem apagada.
- **Isolamento do motor:** o `agy` roda com o perfil redirecionado para a pasta do pendrive (`Dados\pcs\<PC>\agyhome`), então conversas e dados da IA não se espalham pelo PC do cliente.
- **Ferramentas de diagnóstico somente leitura (MCP):** o próprio `.exe` serve como servidor MCP local (`GenioManutencao.exe --mcp`), registrado no `agy` de cada PC como `genio-diagnostico`, com: resumo do sistema, saúde dos discos, erros recentes, serviços com falha, rede, maiores consumidores e Windows Update.
- **Nunca versione** `Dados\`, `*.enc`, `*.dpapi` nem credenciais (o `.gitignore` já cobre).

## O que fica em `Dados\`
| Item | Conteúdo |
|---|---|
| `sessao.enc` | Sessão Google criptografada. |
| `sessao.target` | Nome do alvo do Credential Manager usado pelo `agy` (não é segredo). |
| `motor\agy.exe` | Motor de IA. |
| `pcs\PC_xxxxxxxx\` | Perfil do computador: `state.json`, `timeline.jsonl` (histórico), `agyhome\` (conversas), `workspace\`, `unlock.dpapi`, `injetado.flag`. |
| `regras.json` | Regras do técnico, aplicadas a todos os atendimentos. |
| `exportar\` | PDFs/HTML das conversas exportadas. |
| `logs\` | Registros técnicos para diagnóstico. |

## Limitações conhecidas
- O **modo Seguro** depende da confirmação pelo chat; o motor roda sem pedir aprovação por conta própria.
- O **plano** da conta (ex.: Google AI Pro) não é exposto pelo `agy` fora do terminal interativo; por isso o botão "Ver plano".
- A **cota** do Google oscila: respostas com erro 429 costumam passar ao repetir.
- A 1ª abertura de um arquivo novo é mais lenta por causa do antivírus; o modo `-Leve` (abaixo) reduz esse tempo.
- Testado em Windows 11. A retomada após reinício real do Windows e o desempenho em PCs muito fracos dependem do hardware e ainda estão em validação.

## Compilar
```powershell
.\build.ps1 -AgyPath C:\caminho\agy.exe        # .exe único com o motor embutido (~150 MB), uso pessoal
.\build.ps1 -Leve -AgyPath C:\caminho\agy.exe  # .exe menor + Dados\motor\agy.exe ao lado
.\build.ps1 -SemMotor                           # só o .exe, sem motor (~57 MB), para desenvolvimento
```
A saída fica em `release\GenioManutencao\`. Sem `-AgyPath`, o script procura o `agy` em `%LOCALAPPDATA%\agy\bin\agy.exe`. O `agy.exe` nunca é versionado neste repositório.

## Estrutura do repositório
```
app/            aplicativo (C# / .NET 10 / Avalonia): Services\ (cofre, sessão, motor, MCP) e Ui\
tools/Pack/     comprime o motor para embutir no .exe
build.ps1       gera a pasta final em release\GenioManutencao
.github/        workflows de CI e de release
```

## Desenvolvimento
- Variáveis de teste (só na build Debug): `GENIO_DEMO=1` (motor simulado, não gasta cota) e `GENIO_NOAUTH=1` (usa a sessão já existente no PC).
- `GenioManutencao.exe --selftest` (build Debug) roda os testes de cofre, histórico, reinício, isolamento por PC, cache DPAPI e posse da credencial.
