# Relatório de testes

O executor `tests/Smoke` gera documentos sintéticos determinísticos e usa as fixtures já existentes de exemplo. A suíte não carrega documentos institucionais reais. As comparações visuais usam o renderizador PDF local do Windows. Os bytes da entrada são comparados por SHA-256 nas operações de compactação e nas amostras de benchmark.

## Cobertura e evidência

| Cenário | Evidência observável |
|---|---|
| PDF convencional e texto selecionável | Reabertura estrita, texto e vetores iguais, duas páginas, caixas e orientação preservadas. Duas renderizações iguais em pixels. |
| Digitalizações administrativas de 10, 20, 50 e 100 MB | Entradas com tamanho exato. Todas as cópias atendem ao SED. OCR simulado, dimensões e contagem conferidos em todas as páginas. |
| Textos pequenos, tabelas, carimbos e assinatura manuscrita sintética | Comparação amostral de pixels na primeira página do original e da cópia. Figura lado a lado de 100 MB para conferência visual. |
| QR e Code 39 | Centros dos módulos e barras amostrados no original e na cópia. Leitura com dispositivos operadores ainda pendente. |
| Monocromático e PDF já compacto | Imagem de um bit reaberta e renderizada sem diferença de pixels. PDF dentro do alvo mantém o original. |
| Formulário, campo de assinatura vazio e edição incremental | Campo e valor de AcroForm comparados, aparência e renderização verificadas. Valor mais recente de revisão incremental preservado. |
| Xref híbrida | Fixture com object stream e xref híbrida compactada. Valor do objeto referenciado verificado após reabrir. |
| Assinatura atual e histórica | CMS autoassinado com verificação criptográfica na fixture. Bloqueio da reescrita estrutural inclusive após revisão que oculta o valor da assinatura; a cópia visual assinada exige confirmação específica. |
| Proteção, XFA, corrupção e conteúdo ativo | PDF com senha, restrições sem senha de abertura, XFA, PDF truncado e ação automática sintética são rejeitados sem cópia. |
| Meta SED, personalizada e origem já apta | Faixa entre 9,5 e 10 MB testada com saída de 9.704.324 bytes. A meta rígida personalizada recusa esta saída. Uma amostra AcroForm foi mantida acima de 10 MB sem cópia na tentativa estrutural. |
| Compactação visual | Prioridade estrutural, lote misto, rotação, valor de formulário e campo de assinatura vazio. O perfil interno sem perdas bloqueia o fallback. Anotação de tinta impede a publicação visual. |
| Cópia não assinada | Recusa sem publicar e aceitação com confirmação única. A suíte verifica o arquivo produzido pelo processo distribuído, o limite SED, a ausência de marca nas páginas e o SHA-256 do original. |
| Interface de redução | `tests/Validate-ReductionUi.ps1` usa o executável extraído do ZIP e PDFs sintéticos para verificar o botão único, o fallback padrão com campo de assinatura vazio, a confirmação específica e a identificação da cópia não assinada e os hashes dos originais. |
| Lote, interrupções e disco | Continuidade após erro, colisão de nomes, cancelamento ativo e do restante do lote, destino inválido, limite de escrita e remoção DeleteOnClose em processo de teste terminado à força. Falha física de disco não foi reproduzida. |
| União, conversão de imagens e organização | Regressões originais mantidas. União e ordenação, rotação e extração, JPEG e PNG com orientação, colisões e fila mista PDF/imagem. A ação PDF ativa também é recusada na união. |
| DOCX | Inspeção de relações externas e DTD preservada; regressões verificam que DOCX não é formato suportado e que a conversão direta e em lote é recusada sem iniciar Word. Reexecutar no novo binário. |

O ZIP de validação é executado a partir do conteúdo extraído. O host de testes fornece somente o executor e suas dependências de teste. O trabalhador é o UniFiles.exe extraído do ZIP. O executável autocontido também é consultado diretamente pelo empacotador para confirmar o runtime. Teste de homologação com Windows limpo e captura de tráfego continuam pendentes.

[Benchmark](Benchmark.md) · [Segurança](Seguranca.md) · [Checklist](Homologacao.md)

## Regressão 0.5.3 (194 verificações aprovadas na estação de desenvolvimento)
A suíte adiciona PDFs assinados com anotações e anexos, recusa e consentimento, integridade do original, identificação da cópia e comparação entre GetPixel e LockBits. O teste de interface usa uma fixture assinada com ambos os elementos. O log fornecido pelo operador registra 194 verificações e comparação GetPixel de 160 ms contra LockBits de 1 ms, para cinco repetições; não é medição da compactação integral.

## Regressão 0.5.4 (pendente de execução no Windows)

A build anterior 0.5.3 reportou 194 verificações aprovadas. A nova revisão adiciona testes de ausência de texto sobreposto na cópia assinada, geometria de cobertura integral, estimativa de perfil, progresso do worker e preenchimento imediato da coluna Original. O limite SED de exatamente 10 MB é aceito sem reescrita. A comparação de desempenho total dos PDFs de 79 e 93 páginas precisa ser medida na estação autorizada; não há medição nova nesta entrega.

## Atualizador 0.6.0 — testes adicionados, não executados neste ambiente

UpdateRegression verifica manifesto assinado, alteração de manifesto e ZIP, chave e repositório divergentes, downgrade/versão repetida, redirecionamento HTTPS, caminhos maliciosos e duplicados, executáveis inesperados, rollback e preservação de um PDF alheio à atualização. A build local executará a suíte completa. Ainda é obrigatório validar a troca real de executáveis e o tráfego em Windows antes de liberar o atualizador.
