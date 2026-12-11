# UniFiles

Aplicativo de uso interno para unir, converter, organizar e reduzir PDFs no Windows x64. O processamento é local. O pacote operacional contém o executável, o manual e as licenças. O pacote técnico mantém as evidências e o estado da distribuição. Consulte o checklist de homologação antes de usar documentos institucionais.

## Abrir

Confira o SHA-256 de UniFiles-Windows.zip pelo arquivo UniFiles-Windows.zip.sha256. Extraia o conteúdo para uma pasta local, fora de diretórios compartilhados ou sincronizados. Abra UniFiles.exe. A aplicação não exige instalação, Registro do Windows, terminal ou privilégios administrativos do operador. É portátil, inclui o runtime e pode ser executada por um usuário comum em Windows 10 x64 2004 ou posterior, ou Windows 11 x64. A Univille precisa manter o sistema operacional e os componentes instalados em versões suportadas e corrigidas.

## Reduzir PDFs para a SED

1. Na aba **Reduzir tamanho**, adicione ou arraste até 100 PDFs. O tamanho original aparece imediatamente. Use **SED (até 10 MB)** ou **Limite personalizado**, em MB.
2. A compactação automática prioriza a preservação estrutural, com perfis internos progressivos. Para a SED, qualquer resultado validado de até 10.000.000 bytes é suficiente; a referência de 9.500.000 bytes permanece apenas na classificação diagnóstica. Não há seletor de qualidade nem modo sem tamanho-alvo na interface.
3. Clique em **Reduzir e salvar…**. Escolha um nome novo para um PDF ou uma pasta local para o lote. A fila indica tamanho original, tamanho final, redução e status. Se o original já atende ao máximo SED, não é necessário criar outra cópia. O progresso mostra a etapa, páginas processadas quando mensurável e tempo decorrido. Cada arquivo recebe seu resultado assim que termina.
4. O clique autoriza o fallback visual automático para PDFs não assinados elegíveis. A cópia contém imagens das páginas. Valores de campos simples podem ser redesenhados. A cópia perde OCR, texto selecionável, links e interatividade. Anexos e anotações potencialmente essenciais impedem o fallback automático não assinado. Confira valores, textos pequenos e códigos antes de enviar.
5. Selecione a cópia salva e use **Abrir resultado** para a prévia local. Use **Diagnóstico** para ver as tentativas, os tamanhos medidos e os motivos dos descartes, ou salve o relatório sem identificação em TXT. **Cancelar operação** interrompe a tentativa ativa e pula os itens restantes. As cópias concluídas permanecem na pasta.

Revisões incrementais e referências cruzadas híbridas são elegíveis quando o histórico pode ser verificado. Assinaturas criptográficas da revisão atual e de revisões anteriores bloqueiam a reescrita estrutural. **Reduzir e salvar…** pode oferecer uma cópia sem assinatura após consentimento específico, sem configuração por estação. A cópia tem nome e metadado que a identificam como não assinada, sem marca, faixa ou redução da área útil das páginas. A confirmação específica informa que anexos não são incluídos e comentários/anotações podem não aparecer; o original deve ser consultado e a cópia só deve ser utilizada quando o procedimento de destino permitir essa perda. AcroForms e campos de assinatura vazios conservam a interatividade quando a compactação estrutural passa. Uma assinatura manuscrita incorporada à página segue como conteúdo visual. A verificação de validade e confiança de certificados cabe ao validador institucional autorizado.

## Unir, converter e organizar

Em **Unir e converter**, selecione ou arraste PDF, JPG, JPEG e PNG. Use **Subir** ou **Descer** para ajustar a ordem. As imagens ocuparam uma página sem recorte nas amostras testadas. Para gravar arquivos independentes, marque **Um PDF por arquivo** e escolha uma pasta. Em caso de colisão no lote, veja o sufixo numérico no novo nome.

Em **Organizar páginas**, abra um PDF simples. Use Ctrl ou Shift para selecionar páginas, mova ou arraste a seleção, gire em passos de 90° ou remova páginas. Para extração, informe números originais como `2, 5-7`. Grave uma nova cópia ao concluir. A união e a organização continuam destinadas a PDFs simples.

A conversão DOCX está desabilitada nesta distribuição portátil. O Word não é iniciado.

## Compilar, testar e publicar

Na estação de desenvolvimento, com o SDK e os quatro pacotes NuGet oficiais 10.0.16 já disponíveis em `nuget-offline`, execute `./Build-UniFiles.ps1` no PowerShell. O script compila os testes, publica com o runtime corrigido, valida o ZIP e a interface e gera o pacote técnico. O usuário final não executa esse script.

- Depois de gerar o ZIP operacional com `package.ps1`, execute `tests/Validate-Portable.ps1`. Com a validação concluída, execute `package-technical.ps1` para gerar o ZIP técnico com o relatório correspondente ao SHA-256 do operacional.
- Use SDK .NET 10 corrigido, 10.0.405 ou posterior compatível. Execute `dotnet run --project tests/Smoke/Smoke.csproj -c Release`. `-- --reduction-only` e `-- --engineering-only` executam subconjuntos. As variáveis `UNIFILES_V04_ARTIFACTS` e `UNIFILES_V05_ARTIFACTS` podem salvar figuras produzidas com dados sintéticos.
- Execute `package.ps1` para gerar o ZIP e o SHA-256. A publicação usa .NET 10.0.16 por padrão. `UNIFILES_RUNTIME_VERSION` pode selecionar uma revisão mais recente. O empacotador lê o runtime efetivamente resolvido, gera o SBOM e recusa builds abaixo do mínimo, salvo a opção explícita `-ValidationBuild` para amostras sintéticas. O empacotador publica o executável em uma pasta por versão em `app`.
- QPDF é opcional no benchmark de desenvolvimento via `UNIFILES_QPDF_BENCHMARK`. `UNIFILES_V04_BASELINE` aponta para uma cópia local do executável 0.4. Esses binários não entram na distribuição nova.

## Atualizações pelo GitHub

**Ajuda → Verificar atualizações…** é uma ação voluntária. O aplicativo consulta exclusivamente os arquivos de release do repositório `arturcarletto/UniFiles`, sem enviar documentos, nomes de arquivos, filas, diagnósticos ou telemetria. O processamento PDF continua sem rede. Não há consulta automática na inicialização. Se o GitHub estiver indisponível ou o repositório estiver privado, a aplicação continua funcionando normalmente.

Para preparar a primeira versão com atualizador, o publicador deve executar `./Initialize-UpdateKey.ps1` uma vez, depois `./Build-UniFiles.ps1`. A chave pública fica no código-fonte; a chave privada é criada localmente, protegida por DPAPI (usuário Windows) fora do projeto. Preserve o perfil e providencie recuperação institucional segura. Nunca publique a chave privada nem crie uma nova chave para uma instalação já distribuída.

O repositório de downloads precisa ser público para atualização anônima. Não altere a visibilidade nem publique código ou binários institucionais sem autorização. O GitHub receberá dados normais de rede, como IP. Não há token de acesso no aplicativo. A atualização deve ser testada e homologada antes da distribuição. Veja [Atualizações](docs/Atualizacoes.md) para o fluxo completo de publicação e validação.

## Documentos da entrega

[Diagnóstico da reconstrução visual](docs/Diagnostico-Visual.md) · [Arquitetura e decisões](docs/Arquitetura.md) · [Benchmark](docs/Benchmark.md) · [Relatório de testes](docs/Testes.md) · [Segurança e vulnerabilidades](docs/Seguranca.md) · [Checklist institucional](docs/Homologacao.md) · [SBOM](SBOM.cdx.json)


