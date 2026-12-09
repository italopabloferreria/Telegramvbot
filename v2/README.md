# OnlyPolemic — Telegram Auto Poster V2

## Instalação Windows x64

- Baixe/localize `dist/release/OnlyPolemic-Setup-2.1.0-win-x64.exe`. O executável instala por usuário, inclui .NET e oferece atalho na área de trabalho e FFmpeg via WinGet.
- Use as credenciais da sua própria conta: token do BotFather na tela **Configurações**; App api_id e App api_hash em **Configurar servidor local**. Para **até 2 GB**, escolha **Preparar servidor neste PC** antes de iniciar. Este passo requer WSL 2, internet e pode requerer a habilitação prévia do WSL e reinício do Windows. No modo hospedado (até 50 MB) não precisa de WSL.
- O instalador é produzido sem perfil do Windows, chaves, VHDX ou mídia. O arquivo `.sha256` serve para verificar a integridade. Esta compilação não tem assinatura Authenticode.
- Consulte [primeiros passos](installer/PRIMEIROS-PASSOS.txt). Para empacotar novamente, utilize `installer/build.ps1 -Iscc <caminho-do-ISCC>`.

## Painel de validação Windows

- A janela nativa abre na fila, pausada. O executável de desenvolvimento é TelegramAutoPosterV2.exe na saída Release do projeto TelegramPoster.Desktop. Execute mantendo as DLLs ao lado; não é ainda o Setup.exe.
- Configure o bot publicador em **Configurações**. O token fica protegido pela DPAPI para o usuário atual do Windows. Não copie o token para a conversa nem publique dados do perfil.
- Em **Canais**, adicione o bot como administrador no Telegram e cole o link do canal público, um link de publicação ou um ID numérico. Para privado, use **Copiar link** em uma publicação existente (t.me/c/…). O convite t.me/+ não é um identificador da Bot API. [Especificação dos links](https://core.telegram.org/api/links#message-links) e [conversão de IDs](https://core.telegram.org/api/bots/ids).
- **Buscar canais recentes** oferece sugestões quando o Telegram ainda dispõe dos eventos de alteração do papel do bot. Não lista todos os canais antigos e não salva nenhum vínculo sozinho. Se não aparecer, use o link de uma publicação. A busca não confirma atualizações pendentes e não roda quando há webhook ativo. [Eventos da Bot API](https://core.telegram.org/bots/api#getupdates)
- Em **Biblioteca**, selecione pastas diferentes para prévias e aulas. Em **Editor**, escolha o destino, selecione MP4 ou carregue os arquivos da pasta, organize a ordem, modele a legenda e revise a sequência antes de pôr na fila. Pode importar uma legenda .txt, usar {aula} e {ordem} e salvar um modelo. Os posts gratuitos exigem CTA para o bot VIP; os posts VIP não usam esse CTA.
- Ative a fila explicitamente quando quiser publicar. Envio individual via sendVideo; uma aula por vez, confirmada antes do intervalo e da próxima. A agenda segue o horário local do Windows e o app/PC devem ficar ativos. Pausar não cancela a transferência já em andamento. Uma falha ou entrega incerta bloqueia a fila até revisão.
- Em **Editor → Preparar cortes para o gratuito**, abra a aula completa da pasta VIP. Use o player local e a linha do tempo. Clique em **Marcar início**, avance até o fim do trecho (1–120 s) e clique em **Marcar fim → Gerar clipe**. O preparo fica em segundo plano e o vídeo mantém sua posição e estado de reprodução. Você pode marcar o próximo trecho enquanto gera. **Gerar sugestões** continua disponível como opção por tempo.
- Para revisar um clipe gerado, clique em **Ver**; a aula pausa somente para essa revisão deliberada. Marque os clipes aprovados e use **Levar selecionados ao Editor**. A primeira transferência pede uma pasta de prévias se ainda não há uma salva; somente os clipes marcados são copiados. Revisar legenda e botão VIP, enfileirar e ativar são etapas separadas. Não republica o vídeo completo e não envia nada ao gerar ou transferir.
- Originais permanecem nas pastas. No Editor, o cartão **Marca-d’água VIP** grava opcionalmente o texto escolhido em uma cópia MP4, antes de enfileirar. Há cinco posições; **Salvar texto e posição** não marca as próximas aulas por padrão. Marque **Aplicar nesta sequência VIP** para gerar a cópia; com a caixa desmarcada, usa o original. Requer FFmpeg com drawtext e libx264 no PATH deste PC. A cópia permanece em aulas-marcadas no perfil local para a fila. A opção de streaming é aplicada às cópias preparadas; para original, marque apenas se ele já estiver preparado. Prévia local não valida reprodução no Telegram.
- **Configurações → Configurar servidor local** salva API ID e hash via DPAPI e inicia a distribuição WSL dedicada já provisionada neste PC. Em outro PC, o runtime precisa ser preparado antes. Esse botão não migra o bot nem publica nada. Ensaio em canal privado, upload real acima de 50 MB e Setup.exe final continuam pendentes. O app V1 não é modificado.

## Escolher o canal de acesso nas legendas

- Em **Legendas de publicação → Escolher canal VIP**, o seletor usa seus destinos VIP já vinculados ao bot publicador. Se houver só um, ele fica selecionado. Isso define o acesso exibido para o leitor, não o canal em que o post será enviado.
- Se houver um bot de acesso cadastrado para esse VIP, o app reutiliza seu link. Para um VIP público sem bot de acesso, usa o endereço do canal. No privado, use **Configurar bot de acesso…** e salve uma vez o link que já encaminha aos clientes. O mesmo cadastro está em **Canais → Configurar acesso VIP**. Vincular um canal privado para publicar não revela seu funil de acesso, não cria convite e não torna um link interno público.
- **Botão** aparece embaixo da publicação. **Hiperlink** é a frase clicável dentro da legenda. **Hiperlink e botão** mostram os dois, apontando para o mesmo acesso quando um canal está selecionado. Use **Nenhum · usar links manuais** se quiser escrever URLs específicas.
- A rota de acesso é resolvida antes de enfileirar. Alterar a configuração não edita posts já enfileirados ou enviados. Verifique o destino na revisão.

## Legendas para os cortes

1. Na janela de cortes, use **Escolher legenda padrão** para aplicar um mesmo texto aos marcados, ou **Legenda…** na linha de um clipe para personalizá-lo. **Usar padrão** remove apenas a exceção daquele clipe.
2. O seletor traz **100 textos iniciais** (10 estilos × 10 chamadas), busca por texto e nome e a coleção **Meus modelos**. Você também pode abrir pelo menu **Modelos**. Edite um exemplo e clique **Salvar nos meus modelos** ou comece por **Novo modelo**. **Usar esta legenda** sem salvar vale só para a edição atual.
3. Em **Texto clicável** informe a frase que deve aparecer (por exemplo, **⬇ ACESSAR O VIP ⬇**) e em **URL HTTPS** informe o link de destino, por exemplo um link HTTPS do seu bot. Não é preciso escrever HTML para esse hiperlink. Para a prévia gratuita, configure também o **Link do bot para o botão Acessar o VIP**, no modelo ou no campo geral do Editor. Nenhum endereço real é fornecido nos modelos iniciais.
4. Ao levar os clipes ao Editor, selecione um vídeo para conferir sua legenda e o botão VIP na simulação. A legenda escolhida acompanha o clipe até a fila; a aprovação da fila e a ativação do envio continuam separadas.

## Decisão: até 2 GB por videoaula

- **Padrão para novos perfis: Bot API local em 127.0.0.1:8081.** O modo hospedado é uma alternativa explícita para vídeos de até 50 MB. Não há fallback automático e instalações existentes mantêm o modo salvo. Alterações na configuração só são gravadas após o teste de conexão.
- Canal postado via **Bot API oficial**. O modo hospedado aceita até 50 MB no envio de vídeo. Para aulas maiores, configurar o servidor oficial da Bot API em modo local; não usar login pessoal, fragmentar aulas nem publicar como documento silenciosamente.
- O produto adota, de forma conservadora, 50.000.000 bytes no modo hospedado e 2.000.000.000 bytes no modo local. O limite é por vídeo, não por sequência. Arquivo acima do limite é bloqueado antes da chamada HTTP.
- O servidor oficial precisa de API ID e API hash próprios, além do token do bot publicador. Ambos os conjuntos de credenciais têm escopos diferentes. Se o bot estiver em uso na API hospedada, a migração usa o procedimento oficial de logout; nunca disparar logout automaticamente. Um bot publicador dedicado evita interferir no bot de acesso ao VIP.
- Leituras: [sendVideo](https://core.telegram.org/bots/api#sendvideo), [modo local](https://core.telegram.org/bots/api#using-a-local-bot-api-server), [logOut](https://core.telegram.org/bots/api#logout), [servidor oficial](https://github.com/tdlib/telegram-bot-api).

### Trocar um perfil já conectado na nuvem

1. Em **Configurações → Configurar servidor local**, informe o App api_id e App api_hash. Clique em **Salvar e iniciar**. O servidor usa porta 8081 no loopback. O token do BotFather é uma credencial separada e continua protegido pelo aplicativo. Após reiniciar o PC, use o mesmo botão com os dois campos vazios para iniciar usando os valores salvos.
2. Se o bot já estiver em uso na nuvem, programe a migração antes de usar o mesmo token no servidor local. Siga o passo oficial de logOut; ele pode interromper outros fluxos que usam esse bot, e o retorno à API hospedada fica indisponível por 10 minutos. O aplicativo não executa essa operação sozinho.
3. Em Configurações, selecione Local e teste a conexão com o token já salvo. A confirmação identifica o bot, mas não certifica o tamanho aceito pelo serviço: valide em um canal privado, com um MP4 de teste acima de 50 MB, antes de usar seus canais reais.

## Plano antes da implementação

1. **Transporte C#/.NET, isolado da UI:** validar tamanho e arquivo, limitar destinos de rede à API hospedada HTTPS e ao servidor local em loopback, sem proxy nem redirects, transmitir multipart sem carregar o vídeo inteiro em memória e sinalizar progresso de upload. Integração via sendVideo para MP4, com supports_streaming apenas quando confirmado pela camada de mídia. Mascarar credenciais em mensagens e separar rejeições confirmadas de entregas incertas. Testar sem token real com handler local simulado.
2. **UI/worker:** WPF, estado em JSON local atômico e credenciais DPAPI. Pastas distintas, conexão por link/ID, editor e modelos, fila persistente com um worker, confirmação e intervalo por aula. Verificação de codecs, monitoramento contínuo da pasta e seletor privado dentro do Telegram não fazem parte deste incremento.
3. **Servidor e instalação:** decidir como provisionar o servidor oficial sem baixar binários não verificados; validar em loopback que o serviço realmente está em modo local. Documentar montagem e rollback. Ensaio autorizado em canal privado e com bot dedicado: verificar conexão, upload real acima de 50 MB, reprodução e retomada; só então liberar o Setup.exe da V2. Não alterar a instalação V1 nesta fase.

## Validação do primeiro incremento

No Windows com SDK .NET 10:

    dotnet run --project tests/TelegramPoster.Core.SmokeTests

Os testes de transporte não publicam nem tentam se conectar ao Telegram. A cobertura offline não comprova provisionamento do servidor oficial, reprodução ou upload real de 2 GB.
