# Arquitetura e decisões

O UniFiles 0.5 mantém WinForms, PdfPig e PDFsharp 6.2.4. PdfPig interpreta e verifica os objetos PDF, faz a união e escreve as cópias. PDFsharp continua na organização de páginas existente. Windows.Data.Pdf fornece a prévia local e a reconstrução visual autorizada. GDI+ é usado para imagens. A conversão DOCX está desabilitada na distribuição portátil; nenhum processo do Word é iniciado. A aplicação não adiciona um motor PDF nativo ou um conversor de escritório ao ZIP.

## Causas-raiz na 0.4

| Limitação identificada | Decisão na 0.5 |
|---|---|
| A contagem bruta de marcadores EOF e a exigência de uma única tabela xref barravam documentos antes da análise. | A aplicação identifica finais de revisão, confere os elos do histórico e analisa assinaturas em cada revisão encontrada. |
| A cópia de intervalos físicos entre objetos não modelava objetos sobrepostos, históricos ou xref híbrida. | A saída estrutural contém apenas os objetos ativos alcançáveis e recebe uma nova xref. A leitura posterior compara objetos, dados de streams e evidências por página. |
| A meta SED funcionava como máximo rígido de 9.500.000 bytes. | A versão 0.5.4 aceita a primeira tentativa validada dentro do máximo de 10.000.000 bytes, sem perseguir uma meta menor. O máximo personalizado segue rígido. |
| O trabalhador recebia caminhos e reabria o arquivo original e a área temporária. | O processo pai passa dois identificadores Windows duplicados num canal anônimo e conserva os handles do original e do temporário. |
| Formulários sem candidatos viáveis terminavam sem alternativa. | Reconstrução visual opcional após ciência das consequências. PDFs assinados só permitem cópia visual identificada mediante confirmação específica; documentos protegidos, XFA e conteúdo ativo continuam bloqueados. |

## Alternativas

| Alternativa | Evidência e decisão |
|---|---|
| PdfPig com serialização de objetos e verificação | Resolveu AcroForm incremental e xref híbrida nas amostras. Mantém uma superfície de distribuição menor. Formatos ambíguos podem ser recusados. |
| QPDF local | Na amostra de 50 MB, JPEG 78 produziu 4,15 MB mais rápido do que o UniFiles. Na amostra de 100 MB, o UniFiles produziu 5,29 MB e QPDF JPEG 78 produziu 8,30 MB. QPDF é Apache 2.0 e pode ser reavaliado com uma versão corrigida. O binário instalado para benchmark foi 12.4.2 e ficou fora da distribuição. |
| PDFsharp como motor universal de compactação | O modo Modify reestrutura a árvore de páginas e o salvamento gera metadados. Manter a biblioteca somente na função consolidada de organização evita uma reconstrução geral por esse caminho. PDFsharp 6.5.0 passou para AGPL-3.0-only. |
| Ghostscript/MuPDF | Opções consolidadas de interpretação e imagem com termos AGPL ou comerciais, mudanças de sanitização/preservação a validar e um motor adicional para manter. Avaliadas documentalmente, sem benchmark instalado. |
| Ferramentas comerciais em nuvem | A comparação direta exigiria enviar documentos para serviços externos. A avaliação prática desta entrega usa somente o corpus sintético local e QPDF como referência independente de compactação. |
| Office alternativo local | LibreOffice pode ser avaliado em outro ciclo para DOCX. Ambiente, fidelidade e redistribuição seriam dependências adicionais. A conversão por Word está desabilitada; a inspeção defensiva de DOCX foi preservada para testes. |

Referências primárias ao fim desta seção. [PdfPig 0.1.16](https://github.com/UglyToad/PdfPig/releases/tag/v0.1.16) · [PDFsharp](https://www.nuget.org/packages/PDFsharp/6.2.4) · [Manual QPDF](https://qpdf.readthedocs.io/en/stable/cli.html) · [Licenciamento Artifex](https://artifex.com/licensing)

## Limites de fidelidade

A saída estrutural mantém os objetos semânticos ativos, os conteúdos vetoriais e as caixas das páginas. Recompressão JPEG pode alterar detalhes finos. Streams com filtros ou atributos especiais, perfis de cor, máscaras e JPEGs com determinados metadados permanecem intactos. A estrutura física do arquivo e o encadeamento de revisões são consolidados. Isso também evita transportar lacunas com bytes de objetos descartados. Alguns PDFs dependem de convenções ou tolerâncias específicas de leitores e podem permanecer sem cópia.

A cópia visual conserva o número e o formato visível de páginas na reconversão. Ela perde a estrutura interativa e usa JPEG. O limite visual é 500 páginas, sujeito às cotas de CPU, memória e tempo. O formato visível pode diferir das caixas físicas e o resultado não é equivalente para fins de arquivo, acessibilidade ou assinatura. O aplicativo não oferece um achatamento vetorial geral.
