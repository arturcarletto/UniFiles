# Diagnóstico da reconstrução visual no UniFiles 0.5.1

## Falha reproduzida

O executável 0.5.0 foi extraído do ZIP anterior. O teste enviou a mesma opção de consentimento usada pelo aplicativo. Um AcroForm sintético preenchido com imagem de alta entropia gerou uma cópia visual de 1.278.516 bytes. Uma variante com entrada de catálogo de extensão referenciando um objeto ausente devolveu `Invalid` sem executar a reconstrução. O arquivo era renderizável pelo Windows. A exceção saía de `RewriteLayout` antes de o pipeline chegar à etapa visual. A auditoria do código confirmou outros descartes sem diagnóstico, incluindo limite de bytes aplicado no meio da gravação, erros de renderização e desvios na reabertura.

A análise confirma falhas reproduzíveis em entradas sintéticas. A combinação exata de estruturas dos documentos que motivaram o chamado depende do diagnóstico gerado localmente pela Univille.

## Fluxo corrigido

1. Entrada e destino locais são validados. O original fica aberto somente para leitura, com SHA-256 antes e depois da operação.
2. O processo isolado verifica criptografia, XFA, ações ativas, histórico e assinaturas. O AcroForm segue normalmente para a compactação estrutural sem perdas. Uma falha de reescrita posterior à inspeção pode oferecer a alternativa visual.
3. A aba informa as consequências antes de **Reduzir e salvar…**. Na interface automática da 0.5.4, o clique autoriza o fallback para PDFs não assinados elegíveis. O processo usa o mesmo original bloqueado.
4. O renderizador local recorre a perfis progressivos de imagem. Textos simples, caixas de seleção, botões de opção e seleções simples de combo podem ser redesenhados a partir dos valores do AcroForm. A conversão recusa valores ou posições que não consegue reproduzir com segurança, incluindo campos de senha, alguns campos complexos e fontes fora da cobertura implementada. O layout de um campo redesenhado pode diferir do original.
5. Cada JPEG é decodificado para verificar contraste e perda de detalhes. A cópia PDF é reaberta para comparar número de páginas, orientação e dimensões visíveis, cobertura e bytes das imagens incorporadas. Campos interativos, OCR e texto selecionável não fazem parte desse contrato visual. A saída só é publicada abaixo do máximo escolhido e quando é menor que o original.
6. A assinatura criptográfica atual ou histórica bloqueia a reescrita estrutural. Reduzir e salvar só oferece uma cópia visual após inspeção e confirmação específica. O nome e o título identificam a saída como cópia não assinada, sem marcas nas páginas, e o original permanece intacto.

Documentos criptografados, XFA, ações ativas e históricos inconclusivos ficam fora da reconstrução. Anexos e anotações cujo conteúdo pode não aparecer na renderização bloqueiam a cópia visual automática de PDFs não assinados. Para PDFs assinados, a confirmação específica permite apenas a cópia das páginas e informa explicitamente que anexos são omitidos e anotações podem não aparecer. O diagnóstico diferencia as duas categorias. Uma anotação de tinta é tratada como conteúdo manuscrito, e a assinatura manuscrita já mesclada à página permanece conteúdo visual.

## Diagnóstico sanitizado

Na fila, selecione um resultado e clique em **Diagnóstico**. É possível salvar o relatório manualmente em TXT. Ele contém classificação, tamanhos em bytes, quantidade de páginas e seções xref, estratégia, perfil JPEG, etapa do descarte e, quando aplicável, número da página ou código do sistema. O diagnóstico não inclui nome, caminho, texto de página, valor de campo, identificador do PDF ou hash do original. O menor tamanho exibido é o menor candidato completo validado. Uma gravação interrompida pela cota tem apenas um limite inferior conhecido, indicado separadamente.

Para reproduzir localmente, execute `dotnet run --project tests/Smoke/Smoke.csproj -c Release -- --visual-only` com o executável correspondente. As fixtures geradas usam dois tamanhos de página, crop em uma página, imagem ruidosa e um campo preenchido. Uma variante acrescenta referência ausente em entrada de catálogo alheia à renderização. Outra gira a página do campo e deixa sua aparência vazia. O caso de máximo estrito exige os perfis adicionais. Nenhuma fixture depende de arquivo institucional.

## Validação de distribuição

O roteiro `tests/Validate-Portable.ps1` verifica o hash do ZIP, a arquitetura x64, o runtime incorporado e o executável extraído, e roda a suíte sobre esse trabalhador. A suíte verifica recusa e aceitação pelo processo distribuído, além da ausência de marcas nas páginas e da integridade do original.

O ZIP Windows x64 inclui .NET 10.0.16. A liberação institucional depende de homologação.

