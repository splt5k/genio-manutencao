# Gênio da Manutenção v3.0 (100% Portable)

Assistente de manutenção de PCs com IA, **100% portátil** (`win-x64` self-contained, sem instalador, sem single-file e sem resíduos fora da pasta `./data`). Mantém o painel lateral do PC em tempo real (CPU, RAM, rede, temperaturas, alertas, discos e processos) e transforma a área do chat com controle imediato (`PARAR` / `Esc`), voltar no tempo, reversão verificada, economia de tokens, temas claro/escuro e **ditado por voz em tempo real editável**.

> Windows 10/11 x64 · C# / .NET 10 / Avalonia · Abre sem elevação (`asInvoker`) com auxiliar elevado sob demanda (`GenioHelper.exe`).

## Novidades da 3.0.1
- **Analisar com IA** volta a responder: as ferramentas de diagnóstico são liberadas no motor e comandos seguem bloqueados (a IA propõe, o técnico executa).
- Cartão **Ação sugerida** em linguagem simples, comando recolhido e resultado completo.
- Versão do rodapé, launcher e MCP seguem a do projeto.

## Novidades da 2.0
- **100% portable (`./data`):** todos os dados do app e do motor ficam em `./data` (incluindo `TEMP`, `APPDATA`, `LOCALAPPDATA`, perfil e cache do motor), separados por PC. Migração única de `./Dados` validada por contagem e SHA-256 sem copiar segredos antigos. Lock de instância única (segunda instância abre em somente leitura).
- **Credencial em memória por padrão:** opção **"Lembrar neste pendrive"** protege a sessão com senha mestra de **12+ caracteres**, **Argon2id** (32 MB, 3 iterações) e **AES-256-GCM** (sem depender de DPAPI).
- **PARAR imediato e `Esc`:** botão contextual único (`Enviar` vira **`PARAR`** vermelho durante execução). Reação visual imediata, cancelamento nativo do motor com encerramento forçado em 500 ms se não confirmar, Job Objects separados e 3 classes fixas em `ToolPolicy` (`Interrompível`, `Crítica própria` com prazo de 15 s e `Delegada ao Windows` sem botão forçar).
- **Voltar no tempo:** **`Editar pergunta`** e **`Voltar para aqui`** com `sessionEpoch + turnId`, ramos arquivados como **`Versão anterior`**, barra **`Restaurar conversa`** e reaproveitamento automático de leituras válidas do mesmo PC.
- **Diário e reversão verificada:** `ActionJournal` com intenção gravada antes e resultado depois (`Flush(true)` + checksum). **`Reverter alteração`** cobre serviço, inicialização, registro e arquivo em quarentena (cota de 500 MB sem descarte automático).
- **Economia de tokens:** `LocalRouter` responde consultas diretas (espaço, RAM, temperatura, especificações) e os 4 atalhos iniciais (`PC lento`, `Limpar espaço`, `Internet ruim`, `Verificação completa`) localmente com 0 tokens, sempre oferecendo **`Analisar com IA`**. `ContextBuilder` monta 5 blocos com resumo factual local, limite de 1.500 tokens por ferramenta, logs paginados via `genio_ler_log` e mascaramento de privacidade com **`Ver o que foi enviado`**.
- **Ditado em tempo real editável:** palavras aparecem ao vivo na caixa de texto com `IsReadOnly = false`. Se você corrigir uma palavra mal entendida enquanto fala, a correção é preservada e não é sobrescrita pelo Whisper.
- **Visual limpo com painel do PC preservado:** painel lateral esquerdo mantido visível por padrão (com botão para recolher/expandir), chat em coluna de até 760 px, respostas `Diagnóstico -> Causa -> Ação` recolhíveis, linha expansível de ferramenta, cartão único de aprovação (`Aplicar`/`Cancelar`) e temas claro/escuro.

## Como gerar o release portable
```powershell
.\build.ps1
```
O script publica `GenioHelper.exe` (calculando SHA-256), publica `GenioManutencao.exe` (self-contained `win-x64` sem single-file com o hash do auxiliar embutido), copia o modelo de voz offline (`voz\modelo.bin`) e o motor (`motor\agy.exe`), e gera:
- `release\GenioManutencao\` (pasta pronta para executar dando dois cliques em `GenioManutencao.exe`)
- `release\GenioManutencao-win-x64.zip`
- `release\GenioManutencao-win-x64.zip.sha256`

## Autoteste (Debug)
```powershell
dotnet build app\Helper\GenioHelper.csproj -c Debug --nologo
dotnet build app\Genio.csproj -c Debug --nologo
.\app\bin\Debug\net10.0\win-x64\GenioManutencao.exe --selftest
```
