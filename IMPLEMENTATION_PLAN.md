# Plano — Projeto em Documentos e instalador offline

## Objetivo
Mover o projeto-fonte para Documentos/Projetos e entregar um instalador Windows .exe que coloque o aplicativo em uma pasta escolhida, sem exigir instalação prévia de Python ou pip.

## Estado verificado
- A pasta Documentos real do Windows é D:\01_Pessoal\Documentos.
- D:\01_Pessoal\Documentos\Projetos ainda não existe; deve ser criada.
- O projeto anterior está em D:\01_Pessoal\Documentos\Codex\2026-12-07\pre-2\outputs\telegram-auto-poster.
- Python 3.15.2 e PyInstaller 6.22.3 estão disponíveis; Inno Setup/NSIS não foram encontrados.
- O usuário pediu explicitamente que o projeto fique dentro de Documentos/Projetos.
- Vault canônico na unidade E: continua indisponível neste ambiente.

## Decisão técnica
- Criar fonte em D:\01_Pessoal\Documentos\Projetos\Telegram Auto Poster.
- Empacotar poster.py com PyInstaller como TelegramAutoPoster.exe (inclui runtime Python e dependências).
- Criar um instalador GUI próprio em Python/Tkinter e empacotá-lo também como um único .exe. O instalador inclui o app executável e os arquivos de configuração/documentação, cria pastas de dados e preserva config.json e .env ao atualizar.
- Pasta de instalação padrão: Documentos\Projetos\Telegram Auto Poster\Aplicativo, com opção de escolher outra pasta.
- Configuração inicial começa sem destinos e sem token. O usuário adiciona o token localmente em .env e os destinos manualmente em config.json.
- Nenhuma chamada à Telegram e nenhum segredo serão incluídos no pacote.

## Escopo
- Fonte, testes, documentação e script de build.
- Executáveis de app e setup no diretório dist.
- Criação de atalhos de execução/preview.
- Smoke tests do executável e do instalador em modo teste.

## Fora de escopo
- Publicar no Telegram, criar token, adicionar o bot aos grupos, assinar digitalmente o .exe, ou instalar silenciosamente sem confirmação.
- Hospedar binário online.
- Apagar ou substituir configuração existente do usuário.

## Etapas
1. Copiar projeto atual para o destino pedido e ajustar a execução sem modo explícito para preview, nunca enviar por duplo clique.
2. Implementar instalador Tkinter e payload embarcado, com seleção de pasta, preservação de configuração e atalhos.
3. Preparar build script reproduzível para os dois executáveis e empacotar com PyInstaller.
4. Rodar testes unitários, compilar, smoke-test do app (--help/--preview com config de teste) e validar o payload.
5. Gerar ZIP do projeto-fonte e documentar limites/ativação.

## Aceitação
- Projeto fica em Documents\Projetos\Telegram Auto Poster.
- Existe um Setup .exe funcional e autônomo; não precisa de Python nem pip no PC de destino.
- App instalado inclui Python e requests embutidos, configuração segura e sample .txt.
- Atualização do app não sobrescreve .env/config.json existentes.
- 11+ testes offline passam; app e setup executam em modo smoke-test sem enviar mensagens.
- Setup e docs deixam explícito que o token deve ser guardado localmente, não no chat.

## Riscos e rollback
- PyInstaller pode gerar falso positivo de SmartScreen/antivírus porque binário não é assinado; documentar como build local ainda não assinado.
- Arquivo grande: app e setup são .exe standalone; pode haver alguns dezenas de MB.
- Instalar na pasta de Projetos em vez de LocalAppData é decisão explícita do usuário; o diretório pode conter config/segredo e deve ser privado.
- Rollback: desinstalar removendo só a pasta Aplicativo; preservar config.json, .env e data se necessário. Não apagar a pasta do projeto-fonte.
