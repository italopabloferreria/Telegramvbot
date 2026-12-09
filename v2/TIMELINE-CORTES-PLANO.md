# Editor de cortes durante a reprodução

Pedido confirmado: assistir à aula completa no app, usar botões Inicio/Fim na posição atual e gerar mais de um corte sem interromper a reprodução.

- Tela de cortes: player local da aula inteira com play/pause, saltos de 5 s, slider e tempo atual/duração. Marcar início e marcar fim leem o tempo real do player. Mostram limites capturados e duração, com validação e Erros acionáveis. Prevê cortes de 1–120 s, sempre menores que a aula.
- Gerar clipe captura uma cópia do intervalo e limpa os marcadores para o próximo. A fila local usa um único renderizador FFmpeg em segundo plano. Enquanto gera, o usuário continua navegando e marcando outros trechos; não mudar posição, Source ou playback no caminho do render. Não misturar com a fila de publicações.
- Cortes prontos aparecem desmarcados à direita. Para revisar um clipe local, botão abre o player do Windows e pausa a aula somente nesse caso deliberado. Levar selecionados ao Editor é a etapa existente separada; não enfileira nem publica.
- Cobrir vazio, vídeo incompatível, fim inválido, render parcial, cancelamento da geração e troca de arquivo durante render. Limitar a sessão a 20 cortes. Preservar originais e as prévias geradas anteriormente, sem republicar o VIP.
- Verificar marcação imutável em testes, pipeline FFmpeg, build WPF, posição e funcionamento da janela com o arquivo local. Não iniciar publicação nem acessar serviços externos.

## Presets pedidos durante a implementação

- Biblioteca local com 100 mensagens iniciais em 10 categorias e modelos próprios guardados no perfil. Busca por nome/texto, formulário para adaptar e salvar como modelo, botão para escolher sem publicar. Modelos iniciais não incluem links inventados.
- No editor de cortes, escolher um modelo padrão para os marcados e, opcionalmente, um diferente por clipe. Transferir texto, formato, hiperlink e URL do bot de acesso junto com a referência do clipe; nenhum envio na transferência. O Editor mostra o modelo específico e permite removê-lo para voltar à legenda base.
- Hiperlink da legenda tem texto clicável e URL HTTPS, incluídos com escape HTML; independente do botão VIP, que usa o link t.me do bot. Modelos sem CTA reaproveitam a URL base do Editor. Validar por clipe e novamente antes de enfileirar.
- Testar 100 pares distintos e persistência retrocompatível, composição HTML/escapes, ausência de URLs padrão, build e abertura. Não adicionar nenhum dado particular aos presets iniciais.
