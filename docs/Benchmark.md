# Benchmark de compactação

Execução local com arquivos gerados por `tests/Smoke/Engineering05.cs`. O corpus administrativo tem 1, 2, 5 e 10 páginas no mesmo formato, digitalizações RGB de 2.400 × 1.350 pixels, texto pesquisável simulado por camada OCR, tabela, texto pequeno, carimbo, assinatura manuscrita desenhada, QR e Code 39. Cada entrada tem o tamanho decimal exato indicado. O preenchimento para acertar o número de bytes é composto por comentários PDF. Os arquivos e identificadores são sintéticos.

## Comparação em bytes

| Entrada | UniFiles 0.4 | UniFiles 0.5 | QPDF 12.4.2 sem perdas | QPDF 12.4.2 JPEG 78 |
|---:|---:|---:|---:|---:|
| 10.000.000 | 2.826.483 | 2.826.469 | 2.832.824 | 830.455 |
| 20.000.000 | 5.652.267 | 5.652.243 | 5.664.689 | 1.660.001 |
| 50.000.000 | 6.297.128 | 6.297.074 | 14.160.627 | 4.148.827 |
| 100.000.000 | 5.287.222 | 5.287.118 | 28.319.929 | 8.297.925 |

Todos os resultados do UniFiles 0.5 acima ficaram abaixo do alvo preferencial SED. A amostra de margem SED gerou 9.704.324 bytes a partir de 10.831.110, com status dentro do máximo. A mesma meta personalizada de 9.500.000 bytes recusou a cópia. O teste de formulário de alto ruído ficou acima da meta com redução estrutural. Mediante autorização, a cópia visual ficou abaixo da meta.

O UniFiles preservou dimensões, número de páginas e OCR simulado em todas as páginas das quatro saídas. A primeira página de cada saída foi renderizada e comparada. Foram comparados os centros dos módulos e barras, sem leitura com um decodificador independente. QPDF foi comparado em tamanho e código de saída. As saídas QPDF não passaram pelo mesmo conjunto de testes de fidelidade. A imagem de comparação do caso de 100 MB no diretório de evidências coloca o original à esquerda.

## Método e limites

- As execuções UniFiles 0.5 usam o fluxo integrado, incluindo SHA-256 e processo limitado. A versão 0.4 foi chamada pelo protocolo do trabalhador para obter uma linha de base, fora do fluxo de publicação da 0.4. Tempos de uma passada são registrados na evidência e não são uma comparação estatística de desempenho.
- O perfil sem perdas do QPDF usou geração de object streams, recompressão Flate e nível 9. O perfil JPEG acrescentou `--optimize-images --jpeg-quality=78`. O QPDF local foi usado somente com fixtures geradas pelo teste.
- As quatro entradas administrativas usam uma família de cenas sintéticas. Elas evidenciam escala e fidelidade nesta família. A equivalência com ferramentas comerciais e a capacidade para o acervo da Univille continuam pendentes de homologação local.

[Documentação primária de otimização QPDF](https://qpdf.readthedocs.io/en/stable/cli.html#optimizing-file-size) · [Vetor QR sintético utilizado no teste](https://github.com/zxing/zxing/blob/master/core/src/test/java/com/google/zxing/qrcode/encoder/EncoderTestCase.java)

## Otimização 0.5.4 (a medir)

Diagnósticos locais de 93 e 79 páginas mostraram cinco perfis visuais completos ou interrompidos. A revisão estima os perfis em cinco páginas espaçadas a partir de 24 páginas; o resultado é uma heurística, não um tamanho medido. Se a estimativa falhar, os perfis não tentados continuam disponíveis. Para documentos longos, a gravação interrompe ao ultrapassar o máximo efetivo. A primeira cópia validada dentro do máximo SED encerra o processamento, inclusive na faixa entre 9,5 e 10 MB. As validações finais e os limites de recursos permanecem. O ganho real depende da distribuição do conteúdo e será medido na homologação.
