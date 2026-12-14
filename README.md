# Gênio da Manutenção

Assistente de manutenção de PCs com IA, **portátil**: uma pasta no pendrive, um `.exe`, dois cliques. Janela própria com painel do PC em tempo real e chat com a IA, que diagnostica e repara o computador do cliente a pedido do técnico.

> Windows 10/11 x64. Pede privilégios de Administrador (UAC).

## Requisitos
- O motor de IA é o **`agy`** (CLI do Google Antigravity/Gemini). Este projeto **não inclui nem redistribui** o `agy`: você precisa dele no seu PC (instalado ou copiado) e de uma conta Google com acesso.
- Para compilar: .NET SDK 10.

## Baixar e usar
1. Em **Releases**, baixe o `GenioManutencao-win-x64.zip` e extraia numa pasta do pendrive (ex.: `E:\GenioManutencao\`).
2. Coloque o `agy.exe` em `Dados\motor\` (ou ao lado do `.exe`). Se ele estiver instalado em `%LOCALAPPDATA%\agy\bin`, o Gênio o encontra sozinho.
3. Dê dois cliques no `.exe` e aceite o UAC.
4. **Primeira abertura**: cria `Dados\` ao lado do `.exe`, abre o login Google pelo navegador e pede uma **senha mestra** para proteger a sessão.
5. Descreva o problema ou use os atalhos. A IA só age quando você pede.

## Compilar
```powershell
.\build.ps1 -AgyPath C:\caminho\agy.exe   # .exe único com o motor embutido (~150 MB), uso pessoal
.\build.ps1 -Leve -AgyPath C:\caminho\agy.exe   # .exe menor + Dados\motor\agy.exe ao lado
.\build.ps1 -SemMotor                      # só o .exe, sem motor (é o que o release do GitHub publica)
```
A saída fica em `release\GenioManutencao\`. A 1ª abertura de um arquivo novo em cada PC demora porque o antivírus examina o `.exe` inteiro; as seguintes abrem em ~0,2 s.

## O que fica em `Dados\` (viaja com a pasta)
| Item | Conteúdo |
|---|---|
| `sessao.enc` | Sessão Google criptografada (AES-256-GCM, chave derivada da senha mestra via PBKDF2). Sem a senha, não abre. |
| `sessao.target` | Nome do alvo do Credential Manager usado pelo `agy` (não é segredo). |
| `motor\agy.exe` | Motor de IA. |
| `pcs\PC_xxxxxxxx\` | Um perfil por computador (ID = hash do UUID da placa-mãe): `state.json`, `timeline.jsonl` (histórico), `agyhome\` (conversas), `unlock.dpapi` (senha lembrada, presa àquele PC, expira em 24 h). |
| `logs\` | Registros técnicos. |

## Comportamento
- **PC novo ≠ PC antigo**: zipar a pasta e abrir em outro PC mantém a sessão (pede a senha mestra), mas cria um perfil separado, sem misturar histórico.
- **Reinício no meio do reparo**: o Gênio compara o horário de boot; se mudou e o atendimento estava aberto, mostra "Atendimento em andamento retomado" e continua a conversa e o histórico.
- **Sessão no PC do cliente**: a credencial é gravada no Credential Manager só durante o uso e removida ao sair (inclusive sobras de uma queda). Uma credencial que já existia no PC e não é do Gênio nunca é sobrescrita nem apagada.
- **Sair**: *Pausar* (mantém histórico e conversa, remove a sessão do PC) ou *Encerrar atendimento* (também apaga a senha lembrada).
- **Modos**: *Rápido* (executa o que você pedir), *Seguro* (a IA descreve e espera o seu "pode" no chat antes de qualquer alteração; é confirmação pela conversa, não um bloqueio técnico do motor), *Completo* (autoriza investigação ampla quando você pedir).
- **Painel ao vivo**: CPU, RAM, rede, discos (uso e saúde física), maiores consumidores e alertas (erros do Event Log, serviços com falha, reinício pendente, pouco espaço, temperatura quando a BIOS expõe).
- **Conta, cota e modelo**: botão de login pelo navegador, cota restante por grupo de modelos, escolha de modelo e esforço no chat, troca de senha mestra e *Sair desta conta*. O plano da conta só aparece no terminal do `agy` (botão **Ver plano no terminal do agy**).

## Ferramentas de diagnóstico (MCP)
O próprio `.exe` serve como servidor MCP local (`GenioManutencao.exe --mcp`), registrado no `agy` de cada PC como `genio-diagnostico`. Ferramentas somente leitura: resumo do sistema, saúde dos discos, erros recentes, serviços com falha, rede, maiores consumidores e Windows Update.

## Desenvolvimento
- Código em `app\` (C# / .NET 10 / Avalonia); empacotamento do motor em `tools\Pack`.
- Variáveis de teste (só na build Debug): `GENIO_DEMO=1` (motor simulado), `GENIO_NOAUTH=1` (usa a sessão já existente no PC) e `--selftest` (cofre, histórico, reboot, credenciais).
- Nunca versione `Dados\`, `*.enc`, `*.dpapi` nem credenciais (o `.gitignore` já cobre).
