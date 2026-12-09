# Incremento V2 — painel e fila

- Escopo aprovado por continuidade: UI Windows e integração ao transporte existente, sem substituir V1, migrar o bot para API local ou publicar sem ação explícita.
- Fluxo: Configuração do bot (DPAPI) → verificação do destino → biblioteca (duas raízes separadas) → compositor com modelos e prévia → sequência persistente → ativar fila → histórico.
- Fila: um worker por instância, lock exclusivo do perfil; JSON atômico versionado neste incremento (sem dependência SQL), estado enviando persistido antes de rede, retomada sempre pausada e bloqueio de estado incerto. Horários individuais calculados a partir de confirmação e intervalo; 429 exige retomada manual respeitando retry_after. Bloquear alterações que comprometam mídia/destino durante envio.
- Guardas: somente MP4; teto por modo; validar origem antes de enfileirar e enviar, hash no arquivo aberto para upload, revalidar papel do destino e o bot, nenhuma credencial no JSON de trabalho. Templates e prévia sem publicação. CTA opcional para VIP e obrigatório para grátis.
- Conexão: link público/@, link de uma publicação privada t.me/c ou ID numérico; seletor de canal privado por conversa autenticada ainda não implementado. Não consumir getUpdates de bot existente sem projeto de vinculação. Perfil local não compartilha estado com V1. Bot de acesso VIP permanece separado.
- UI: seguir protótipo verde discreto, foco na fila com ações e estados explícitos; teclado/alto DPI e elementos nativos. Estado inicial não configurado, sem dados fabricados.
- Verificar build Release, lógica offline com cenários de fila e API, smoke de janela real. Próximo gate: API oficial local provisionada + bot dedicado e destino privado autorizado + MP4 acima de 50 MB; só então considerar Setup.exe V2 final.
