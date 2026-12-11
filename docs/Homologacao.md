# Checklist de homologação institucional

Classificação baseada nas evidências anteriores à build 0.5.4. Reexecutar a validação do novo binário antes de aplicar as aprovações técnicas. **Aprovado** significa evidência sintética ou técnica para o critério descrito. A homologação com o acervo institucional é independente. **Reprovado** impede adoção. **Pendente de validação** identifica ausência de evidência suficiente. **Não aplicável** indica que o candidato não usa o componente ou a operação.

| Requisito | Estado | Evidência ou condição restante |
|---|---|---|
| Inspeção do projeto, causas-raiz e decisões | Aprovado | Arquitetura e decisões documentadas. |
| Comparação de alternativas e dependências mínimas | Aprovado | Comparação local de UniFiles 0.4, UniFiles 0.5 e QPDF, mais análise de licenciamento e manutenção. |
| Capacidade comparável à de ferramentas comerciais | Pendente de validação | Boa redução no corpus sintético. Falta comparação autorizada, local, com corpus institucional e ferramenta de referência. |
| SED de 9.500.000 / 10.000.000 bytes, meta personalizada, lote e cancelamento | Aprovado | Testes com saída abaixo do alvo, na margem e acima do máximo quando nenhuma cópia segura é possível. Origem dentro do limite identificada. |
| Preservação de campos, OCR, geometria e informação relevante | Aprovado | Testes estruturais e visuais em amostras. A reconstrução visual perde estrutura por decisão explícita. |
| AcroForms, campo vazio, revisões incrementais e xref híbrida | Aprovado | Fixtures abertas e verificadas. Formatos ambíguos e histórico acima dos limites continuam elegíveis apenas quando verificáveis. |
| Validade de assinaturas e proteção contra reescrita | Aprovado | Originais assinados mantidos e SHA-256 conferido. PDF criptografado e XFA não são reconstruídos. |
| Alternativa destrutiva somente com autorização explícita | Aprovado | Cópia visual marcada e consentimento obrigatório na interface. O teste confirma ausência de publicação sem autorização. |
| Aplicativo sem integrações remotas ou envio próprio | Aprovado | Revisão do código e execução local no ambiente restrito. |
| Ausência de tráfego em estação e ausência de sincronização real | Pendente de validação | Validar e registrar o tráfego em VM sem adaptador e em estação com bloqueio de saída e pastas locais fora de sincronização. |
| Isolamento e privilégios mínimos | Pendente de validação | Teste com conta de integridade média e limites de Job na compactação. Política de egress, isolamento de Windows e todas as ferramentas no desktop institucional ainda requerem aprovação. |
| Argumentos, caminhos, DLLs, concorrência e temporários | Aprovado | Controles defensivos implementados e testes negativos pertinentes. Riscos residuais documentados no relatório de segurança. |
| PDFs maliciosos em ambiente de homologação dedicado | Pendente de validação | Truncamento, URI inerte e bloqueios sintéticos executados. Não houve campanha de fuzzing ou corpus malicioso em VM segregada. |
| Disco, cancelamento e interrupções | Pendente de validação | Cota, destino inválido, cancelamento e DeleteOnClose passaram. Queda do sistema durante publicação e falha física ainda não exercitadas. |
| União, organização e conversão de imagens | Aprovado | Regressões existentes e preview local preservados. |
| Conversão DOCX | Não aplicável | Desabilitada na distribuição portátil. |
| Inventário, licenças e relatório de vulnerabilidades | Aprovado | SBOM CycloneDX, avisos de redistribuição e relatório entregues. Verificação automatizada recente de advisories permanece pendente. |
| Runtime corrigido na distribuição | Pendente de revalidação | O candidato 0.5.4 exige nova build com SDK 10.0.405 e runtime 10.0.16 incorporado. Consulte o novo test-results/Smoke-zip.txt. |
| ZIP x64 autossuficiente e SHA-256 | Pendente de revalidação | Executar Build-UniFiles.ps1 e conferir a evidência do novo ZIP. |
| Execução em imagem Windows x64 limpa e sem ferramentas de desenvolvimento | Pendente de validação | Execução do trabalhador autocontido testada sem invocar ferramentas de desenvolvimento. O host foi usado para desenvolvimento e não é uma imagem limpa. |
| Leitura efetiva de QR/Code 39 e autorização para documentos reais | Pendente de validação | Módulos e barras preservados no teste automático. Fazer leitura com scanner e homologar no fluxo real usando operadores autorizados. |
| Redistribuição de QPDF, Ghostscript e MuPDF | Não aplicável | Ausentes do ZIP. |
| Documentos, registros e parecer do projeto | Aprovado | Código, guia, arquitetura, benchmark, teste, segurança, SBOM, checksum e este checklist. |

## Verificações de liberação da TI

1. Conferir o SHA-256 do pacote operacional contra o registro do pacote técnico. Conferir SBOM, avisos de segurança atuais e licenças. Reter o ZIP anterior apenas no repositório de validação.
2. Extrair o ZIP recompilado em uma VM Windows x64 limpa. Usar conta padrão e executar sem adaptador de rede. Registrar arquitetura, versões, resultado de abertura e execução das operações principais.
3. Repetir com a configuração institucional pretendida e confirmar ausência de tráfego da aplicação e de processos auxiliares. Verificar exclusão de sincronização, proteção de pastas, permissões de escrita e políticas de dumps.
4. Confirmar o bloqueio de DOCX e testar falhas de disco e interrupções com arquivos sintéticos.
5. Fazer amostragem local de documentos administrativos reais. Verificar limites SED, legibilidade, OCR, códigos, campos interativos e assinaturas com os operadores autorizados. Registrar as aprovações de TI, segurança e setor de bolsas.

## Critérios adicionais para a versão com atualizador

Pendente: executar os testes de assinatura, adulteração, downgrade, ZIP inválido, substituição e rollback; testar uma atualização real de duas versões assinadas em Windows x64 limpo, sem administrador; testar rede indisponível e cancelamento; capturar tráfego do processamento documental separado da consulta explícita; confirmar autorização para o repositório e custódia institucional da chave. Não promover a release a produção até concluir essas verificações.
