# Cortes locais para o canal gratuito — incremento V2

Objetivo: após o primeiro envio VIP confirmado, preparar cortes de mila.mp4 para o usuário conferir e selecionar. O video completo não será enviado novamente; não enfileirar nem publicar nada no gratuito nesta rodada.

- UI: **Editor → Preparar cortes** abre um painel de seleção. Origem MP4 da pasta de aulas VIP. Sugestão de três trechos distribuídos (sem análise de conteúdo); também suporta informar início e duração. Preview local, caixas inicialmente desmarcadas, ordem de transferência igual à lista.
- Render: FFmpeg transcoda cada trecho em MP4 H.264/AAC, limitando dimensão e tamanho. Arquivos privados para rascunho no perfil, sem tocar na origem. Gerar não publica. Tratar erro, fonte inválida, plano vazio, FFmpeg ausente e cancelamento.
- Transferência: usuário seleciona trechos e destino gratuito identificado como tal. Usa a pasta de prévias salva ou escolhe uma pasta separada; somente os cortes escolhidos são copiados para lá. O Editor exige legenda/CTA e revisão normal. Não ativar a fila, não automar postagem nem disparar novo VIP. Nova foto/álbum e dependência programável permanecem fora desta rodada.
- Validação: testar sugestões, ranges, saída e duração com MP4 sintético, preparar os três cortes reais localmente e deixar o painel aberto sem selecionar nada. Revalidar que não houve alterações no estado dos envios. Não enviar o arquivo de origem ou qualquer corte a serviços externos.
