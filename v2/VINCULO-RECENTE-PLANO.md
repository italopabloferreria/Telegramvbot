# Vincular pelo histórico recente do bot

- Evidência: destino gratuito já está salvo, VIP ainda não. O usuário colou um convite t.me/+; isso não identifica um canal para getChat. Teste do vídeo não pode publicar no único destino salvo, que é gratuito.
- Implementar busca pontual de canais/grupos a partir de eventos recentes my_chat_member, não uma lista de todos os chats nem monitoramento automático. Solicitar getWebhookInfo antes; se houver webhook ativo, não consultar getUpdates. getUpdates sem offset e sem allowed_updates: não confirmar eventos, alterar assinatura ou tentar alterar webhook. Não imprimir conteúdo de mensagens ou IDs no console.
- Mostrar apenas candidatos ainda não cadastrados que apareçam como administrados nos eventos, usando último estado por chat. Zero resultados explica link de publicação como fallback. Selecionar candidato preenche o ID; o usuário ainda define Gratuito/VIP e confirma o destino. A verificação normal de permissões permanece como autoridade.
- Testes offline: filtros, ausência de offset/allowed_updates, saída com webhook, vínculo manual intacto. Sem publicação; validação local do MP4 e verificação da janela.
