# Ativação local — Bot API de 2 GB

## Contexto e gate
O usuário já obteve API ID e API hash. O WSL 2 está disponível; não há servidor na porta 8081 ou ferramentas C++ nativas instaladas. O perfil do app usa a API hospedada. O Vault canônico não está acessível neste ambiente. Não alterar a credencial do bot, executar logOut, mexer no webhook nem publicar nesta etapa.

## Implementação
1. Importar um Alpine dedicado ao projeto no WSL (isolado da distribuição docker-desktop, VHDX fora do Git), a partir do minirootfs do CDN Alpine e SHA-256 publicado. Usar o pacote assinado telegram-bot-api do repositório oficial Alpine Edge, cujo upstream é o servidor oficial TDLib. Desabilitar montagem automática de drives e interoperabilidade Windows nesta distribuição. O servidor opera com usuário Linux sem privilégios.
2. Preparar um configurador Windows interativo com campo mascarado. Guardar API ID/hash protegidos com DPAPI do usuário atual, fora da pasta de código. Passar as duas credenciais por pipe para o serviço WSL, nunca na linha de comando nem em um log. Usar modo local, endereço 127.0.0.1 e porta 8081, sem encaminhamento público. Iniciar manualmente; sem tarefa agendada ou serviço global do Windows.
3. Verificar versão/opções do servidor, que o script lê parâmetros corretos e que o loopback responde a uma sonda sem credenciais; não comunicar ao Telegram token de produção.
4. Após a entrada interativa, validar prontidão HTTP. Separadamente, verificar se o bot é dedicado e se outro serviço usa a API hospedada. Só migrar com confirmação explícita; logout afeta operação na nuvem. Vincular canal privado de teste e pedir autorização antes de publicar um MP4 acima de 50 MB.

## Referências
- [Servidor upstream](https://github.com/tdlib/telegram-bot-api)
- [Pacote Alpine x86_64](https://pkgs.alpinelinux.org/package/edge/testing/x86_64/telegram-bot-api)
- [Importação WSL](https://learn.microsoft.com/windows/wsl/use-custom-distro)
- [Regras para a migração](https://core.telegram.org/bots/api#logout)

## Reversão
Parar apenas a distribuição dedicada, sem mexer em docker-desktop, WSL global ou na instalação V1/V2 do Windows. Se desativar permanentemente, preservar backup do VHDX e solicitar confirmação antes de remover a distribuição ou as credenciais. Nenhum dado do aplicativo vai para o Git.

## Preparação verificada no computador do projeto

- Distro WSL 2: PolemicBotApi (Alpine). A imagem minirootfs 3.25.0 x86_64 foi verificada com o SHA-256 publicado pelo CDN. Binário instalado por apk a partir do Alpine Edge: telegram-bot-api 10.5-r0.
- Automount e interoperabilidade Windows desativados na distro dedicada. Usuário do servidor: botapi. Dados do servidor em /var/lib/polemic-bot-api. A fonte do iniciador sem segredos fica em local-api/run-local.sh; no WSL é /usr/local/bin/polemic-bot-api.
- Smoke: o servidor em modo local respondeu a uma rota anônima no loopback 127.0.0.1:18081; netstat confirmou a escuta apenas no loopback. A instância de teste usou credenciais sintéticas, não acionou rota de bot e foi parada. O perfil real ainda depende da entrada manual dos valores.
- O novo painel recebe as duas credenciais localmente e salva local-api.protected no perfil Windows somente após confirmar a porta 8081. Resultado de conexão não certifica que as credenciais são válidas para o bot, nem garante upload de 2 GB; isso depende do teste posterior.
