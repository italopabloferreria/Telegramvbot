# Arquitetura — Telegram Auto Poster

## Visão geral

Processo Python local que lê arquivos da pasta inbox, monta legenda e metadados de sidecar, aplica allowlist de destinos e envia mídia pela Telegram Bot API. SQLite local é a fonte de verdade da fila e das entregas por destino.

## Componentes

- Configuração: config.json define caminhos relativos ao projeto, destinos permitidos, intervalo de varredura, rate limit, timeout e política de legenda.
- Segredos: TELEGRAM_BOT_TOKEN carregado de .env (ou variável de ambiente). O token nunca é escrito no banco nem nos logs.
- Ingestão: cada arquivo de mídia pode ter nome.txt para legenda e nome.json para horário/destinos/formato.
- Transporte: HTTPS via requests para sendPhoto, sendVideo, sendAudio ou sendDocument.
- Persistência: data/state.sqlite3 guarda identidade do arquivo e status de cada destino.
- Arquivamento: após todas as entregas confirmadas, move a mídia e os sidecars para data/publicados.
- Observabilidade: console e data/poster.log.

## Fluxo

1. Enumerar arquivos regulares em inbox, ignorando sidecars .txt/.json e arquivos ocultos.
2. Aguardar a idade mínima configurada e carregar sidecar/caption.
3. Calcular SHA-256 e criar registro estável do post; gerar entregas pendentes apenas para destinos selecionados e permitidos. A transição pending → sending é atômica no SQLite para evitar duas execuções concorrentes enviando a mesma entrega.
4. Em --preview, mostrar legenda/destinos sem rede. Em --once/--watch, enviar sequencialmente com intervalo configurável.
5. Registrar sucesso com message_id. Erros de API rejeitados ficam failed e elegíveis para retry; timeout ou resposta ambígua fica uncertain e interrompe repetição automática.
6. Arquivar a mídia e sidecars somente após sucesso confirmado em todos os destinos.

## Segurança

- Allowlist estrita: sidecars não podem adicionar chat IDs; selecionam somente nomes da configuração.
- Telegram token vem de variável de ambiente; logs omitem URL do endpoint, que contém o token.
- Timeout de rede ambíguo nunca é retry automático.
- O arquivo de configuração de exemplo não ativa uma legenda global e começa sem destinos autorizados; exige configuração deliberada antes do envio.
- Nenhuma postagem ocorre em validate/preview.
- Sem login de conta pessoal, scraping, descoberta de grupo ou envio para destinos externos não configurados.

## Dados e retenção

SQLite mantém hash, nome relativo, legenda usada, timestamps, tentativas e message_id. Backups do estado devem ser protegidos, pois legendas e nomes de arquivo podem ser privados. O usuário pode arquivar ou apagar o banco depois de revisar os arquivos, mas isso remove a proteção contra repostagem.

## Limites e recuperação

- O computador precisa ficar ligado para --watch.
- O envio exige que o bot tenha direito de publicar e que o destino esteja corretamente configurado.
- Uma falha de rede após o envio pode deixar status uncertain; verifique manualmente antes de reprocessar.
- Para recuperar um erro rejeitado conhecido, corrija a causa e use --retry-failed. Para status uncertain, use --retry-uncertain apenas com confirmação explícita do risco de duplicação.
- Nenhuma chamada real à Telegram é feita durante criação do projeto ou execução dos testes.

## Empacotamento Windows

- PyInstaller empacota o programa em TelegramAutoPoster.exe com runtime Python e dependências, inclusive requests e certificados CA; a máquina de destino não precisa de Python/pip.
- Um segundo executável GUI de setup embute o executável do app, a configuração de exemplo, documentação e legenda .txt de amostra.
- O setup instala por padrão em Documentos/Projetos/Telegram Auto Poster/Aplicativo, permite escolher outro caminho, cria diretórios de dados e tenta criar atalhos de prévia/monitoramento.
- config.json e .env só são inicializados se não existirem. Atualizações substituem o executável e exemplos, mas preservam configurações, token e estado local existentes.
- Os builds não são assinados; SmartScreen/antivírus pode apresentar alerta. Não há download de runtime nem chamada à Telegram durante instalação.

