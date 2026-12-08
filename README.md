# Telegram Auto Poster

Automação local para publicar arquivos de uma pasta em canais e grupos Telegram configurados por você. Usa a Bot API oficial; não automatiza uma conta pessoal nem procura grupos. O bot só envia aos destinos explicitamente listados em config.json.

## Como funciona

1. Coloque uma mídia em data/inbox.
2. Para uma legenda específica, crie ao lado um arquivo com o mesmo nome-base e extensão .txt. Ex.: aula.mp4 + aula.txt.
3. Se não houver legenda ao lado, usa o arquivo definido em default_caption_file; sem legenda, a configuração de exemplo interrompe o item em vez de publicar um caption inventado.
4. Opcionalmente crie um JSON pareado para definir horário, destinos e tipo de envio.
5. Rode em prévia, revise a fila e só então use --once ou --watch para enviar.
6. Após o sucesso em todos os destinos, a mídia e seus arquivos laterais são movidos para data/publicados. O SQLite registra cada envio para evitar republicação.

O arquivo legenda-exemplo.txt mostra uma legenda HTML com links clicáveis. Para legendas HTML, escreva o link como <a href="https://exemplo.com">texto clicável</a>. Para URLs com parâmetros, use &amp; no lugar de & dentro do atributo href. A Bot API aceita HTML para legendas; o limite atual documentado é 1.024 caracteres após o processamento da formatação. Veja https://core.telegram.org/bots/api.

## Requisitos

- Windows 10/11 (também funciona em outros sistemas com Python).
- Para executar pelo instalador pronto, não precisa de Python nem pip: o executável inclui runtime Python e dependências.
- Para executar pelo código-fonte, use Python 3.10 ou superior.
- Um bot criado por você via BotFather, com o bot adicionado ao canal/grupo e permissão para publicar.
- IDs/username dos destinos adicionados à allowlist em config.json.
- A máquina precisa permanecer ligada e conectada durante a publicação.

## Instalação pronta do Windows (recomendada)

Abra dist/Instalar Telegram Auto Poster.exe e escolha a pasta. O padrão é Documentos/Projetos/Telegram Auto Poster/Aplicativo. O instalador inclui o runtime Python e a biblioteca requests dentro dos executáveis; não baixa nem instala Python/pip no computador de destino. Ele cria config.json e .env de exemplo somente se ainda não existirem, cria as pastas de dados e tenta adicionar atalhos para prévia/monitoramento. Atualizações preservam config.json e .env existentes.

Após instalar, abra a pasta escolhida:

1. Edite config.json e adicione os destinos autorizados.
2. Edite .env e coloque o token do BotFather localmente.
3. Execute TelegramAutoPoster.exe --preview e confira os arquivos/destinos.
4. Use TelegramAutoPoster.exe --once para uma rodada ou --watch para monitoramento contínuo.

O executável é um build local não assinado; o SmartScreen/antivírus pode mostrar um aviso. Revise o pacote e permita a execução somente se reconhecer a origem.

Para recriar os executáveis a partir do código-fonte, instale os requisitos de build e rode build.ps1:

    python -m pip install -r requirements-build.txt
    .\build.ps1

## Instalação no Windows (PowerShell)

Abra PowerShell nesta pasta:

    py -3 -m venv .venv
    .\.venv\Scripts\Activate.ps1
    python -m pip install --upgrade pip
    pip install -r requirements.txt
    Copy-Item config.example.json config.json
    Copy-Item .env.example .env

Edite config.json e inclua somente seus canais/grupos na lista allowed_destinations (o exemplo começa vazia de propósito para impedir um envio acidental). Edite .env e coloque o token do bot. Não compartilhe o token; quem o obtiver pode controlar o bot. O arquivo .env é ignorado pelo Git.

Para gerar um bot, use o Telegram com o BotFather, guarde o token apenas no arquivo .env, adicione o bot aos seus grupos/canais e dê a permissão necessária para publicar. Nunca cole o token neste chat.

Edite allowed_destinations. Para um canal público use o username como @meucanal; para canais privados/grupos use o chat_id numérico, geralmente com prefixo -100 em canais/supergrupos. A Bot API não consegue adivinhar o ID correto a partir do nome local. O bot precisa ter sido adicionado ao destino e autorizado a enviar mensagens/mídia.

Para monitorar uma pasta diferente de data/inbox, troque inbox_dir por um caminho absoluto, por exemplo D:/Telegram/Fila (barras normais evitam escapes no JSON).

## Prévia e execução

Primeiro valide a configuração e a presença do token:

    python poster.py --validate

Veja a fila sem enviar nada:

    python poster.py --preview

Envie os itens atualmente prontos uma vez:

    python poster.py --once

Mantenha a pasta sendo verificada continuamente:

    python poster.py --watch

Sem um modo explícito, o executável abre uma prévia e não envia. Não rode --once/--watch até revisar os destinos e a saída de --preview. --preview não chama o Telegram. --validate apenas valida arquivos e token; não testa permissão nem publica.

## Arquivos de legenda

### Uma legenda para cada mídia

    data/inbox/
      promocao.mp4
      promocao.txt

Conteúdo de promocao.txt:

    Novo vídeo disponível!
    <a href="https://exemplo.com/curso">Acesse o curso aqui</a>

Para uma mídia chamada promocao.mp4, o sidecar promocao.txt é a legenda. Para publicar um arquivo de texto chamado relatorio.txt, use relatorio.txt.caption.txt como legenda, evitando a ambiguidade entre mídia e sidecar.

HTML é o formato recomendado. São suportadas as tags documentadas pela Telegram, incluindo a tag <a>. Caracteres <, > e & usados como texto literal devem ser escapados como &lt;, &gt; e &amp;. Em href, também escape & como &amp;.

Variáveis que podem aparecer na legenda:
- {{filename}}: nome do arquivo com extensão.
- {{stem}}: nome-base sem extensão.
- {{ext}}: extensão, sem ponto.

Exemplo: Novo material: {{filename}}.

### Legenda padrão

Para usar uma legenda padrão em mídias sem seu próprio arquivo .txt, copie default-caption.example.txt para default-caption.txt e defina default_caption_file como default-caption.txt em config.json. O fallback pode ser filename, empty ou error; o exemplo usa error para não publicar se faltar uma legenda.

### Horário e destinos específicos

Crie um arquivo JSON com o mesmo nome-base da mídia, ex.: promocao.json. Formato:

    {
      "schedule_at": "2026-12-08T10:30:00-03:00",
      "targets": ["canal principal"],
      "send_as": "auto"
    }

schedule_at aceita data/hora ISO-8601 com fuso explícito. Sem esse campo, publica na próxima execução. targets é uma lista de nomes definidos em config.json; se omitida, envia a todos os destinos configurados. send_as pode ser auto ou document. Em auto, JPG/PNG vão como foto, MP4 como vídeo, MP3/M4A como áudio e os demais como documento. Usar document mantém o arquivo como anexo genérico.

## Comportamento de fila e falhas

- Um item é enviado sequencialmente para cada destino da allowlist.
- SQLite em data/state.sqlite3 registra cada destino individualmente. Itens já enviados não são enviados novamente em execuções subsequentes.
- Arquivos são arquivados apenas depois do sucesso em todos os destinos.
- Erros 4xx (exceto 429) ficam como failed e exigem correção antes de --retry-failed. Respostas 429 usam o retry_after retornado pela API, respeitando max_attempts.
- Respostas HTTP ambíguas/timeouts são marcadas uncertain e não são reenviadas automaticamente, para reduzir risco de duplicação. Revise o destino manualmente antes de qualquer repetição.
- Arquivos recém-copiados aguardam minimum_file_age_seconds antes de entrar na fila.
- Logs locais em data/poster.log não incluem o token.
- Limite de taxa de publicação configurável com post_interval_seconds. Respeite as regras do Telegram e do próprio grupo.

## Comandos adicionais

    python poster.py --once --retry-failed
    python poster.py --once --retry-uncertain --confirm-possible-duplicate
    python poster.py --status

O segundo comando só deve ser usado após verificar manualmente se a postagem chegou ao destino. Uma resposta ambígua pode ter sido publicada mesmo sem confirmação do bot.

## Segurança e privacidade

- Não envie tokens no chat nem os coloque no config.json.
- Não configure destinos que você não administra ou onde não tenha autorização explícita.
- O bot é local: desligar o computador interrompe o monitoramento.
- Não inclua material protegido/confidencial sem direito de publicação.
- A pasta state.sqlite3 contém nomes de arquivos, legendas e status de envio; proteja o computador/backup.
- Revogar token no BotFather invalida a credencial comprometida. Depois atualize o .env local.

## Solução de problemas

- 400/403: confira chat_id/username e se o bot foi adicionado com permissão de envio.
- 429: o bot aguarda retry_after informado pela API.
- Caption inválida: confira as tags HTML e escape de caracteres reservados. Corrija o .txt e tente novamente com --retry-failed.
- Item sem legenda: confira o .txt ao lado, default_caption_file e caption_fallback.
- Arquivos duplicados em conteúdo e caminho: o estado é chaveado pelo caminho relativo e hash; para forçar uma nova publicação intencional, renomeie o arquivo ou limpe cuidadosamente o estado SQLite após backup.
- uncertain: confira manualmente o histórico do canal/grupo; não repita sem avaliar duplicação.
- Arquivo não aparece na prévia: confira a idade mínima, extensão/estabilidade, sidecar, horário programado e pasta inbox.

## Testes

    python -m unittest discover -s tests -v

Os testes são locais e não usam token nem fazem chamadas à API.

