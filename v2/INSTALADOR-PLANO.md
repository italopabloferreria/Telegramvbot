# OnlyPolemic — distribuição Windows

- Marca: ícone vetorial original (O/play/canto VIP), PNG de prévia e ICO multirresolução, aplicado à janela, ao executável, ao Setup e aos atalhos.
- Instalador por usuário x64, autossuficiente em .NET. O setup só contém os arquivos publicados a partir de uma pasta nova, mais documentação e bootstrap, nunca perfil, credenciais ou VHDX deste PC. Menu Iniciar, atalho opcional na área de trabalho e desinstalador que preserva o perfil.
- Cortes e marca-d'água: ação de instalação de FFmpeg via pacote oficial do catálogo WinGet, opcional, com instrução em caso de falha. Não redistribuir binários FFmpeg sem seus termos e fontes correspondentes.
- 2 GB (padrão): assistente local com provisionamento independente da distribuição WSL existente: raiz Alpine verificada, pacote assinado da documentação, conta Linux sem privilégios, localhost, sem acesso aos discos do Windows. Habilitação do WSL, quando necessário, é ação explícita do usuário e pode exigir reinício. Não importar/exportar uma imagem que tenha sido usada com conta pessoal. Usuário fornece api_id/hash e token próprios. Não migrar bot automaticamente.
- Validação: build, testes offline, importação e sonda local de uma distro temporária se possível, teste de instalação em diretório distinto sem substituir o app em uso, inspeção de atalhos/ícones e execução da versão de validação sem publicar. Instalador sem certificado de assinatura próprio.

