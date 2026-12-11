# Relatório de segurança e vulnerabilidades

O candidato UniFiles 0.6.0 deve ser publicado com .NET 10.0.16 incorporado, SDK 10.0.405 e pacotes oficiais locais. A versão anterior tinha evidência de teste com esse runtime; o novo binário deve ser recompilado e revalidado. A liberação institucional depende de homologação.

## Superfícies revisadas

| Superfície | Controles verificados por código ou teste | Limite residual |
|---|---|---|
| Serviços externos | Sem upload, telemetria própria ou sincronização. HTTP somente na ação explícita de atualização, por HTTPS para hosts GitHub permitidos; nenhum dado documental é passado ao atualizador. Prévia local. | A captura de rede precisa distinguir a ação de atualização da rotina de processamento documental. O atualizador ainda exige validação de integração no Windows. |
| Parser e PDF ativo | Caminho de redução em processo separado, parser estrito, bloqueio de ações automáticas externas e código ativo conhecido, classificação de criptografia, XFA e assinaturas em revisões. | Defesas não equivalem a sanitização geral de PDF ou isolamento de rede por token. WinRT/GDI+ são componentes do Windows. Testes usaram arquivos sintéticos, incluindo truncamento e ação inerte, sem reproduzir vulnerabilidades conhecidas. |
| Injeção de argumentos | Executável e argumento do trabalhador fixos. Canal binário anônimo transporta dois handles e opções. Nenhum caminho ou dado do PDF vira argumento do shell. | A pasta extraída precisa ser confiável e protegida contra alterações de terceiros. |
| Caminhos e sincronização | Caminhos absolutos em volumes locais. Recusa UNC, fluxos NTFS alternativos, redirecionamentos e atributos de recall. Nome novo com criação exclusiva. | Um arquivo totalmente local e hidratado pode estar numa pasta sincronizada sem apresentar os atributos bloqueados. A TI precisa excluir dessa rotina pastas sincronizadas, atalhos especiais, serviços de backup externo sem autorização e diretórios partilhados. |
| Race conditions e integridade | Handle somente leitura sem permissão de gravação ou exclusão compartilhada, SHA-256 antes e depois, temporário exclusivo, publicação atômica sem sobrescrita. O trabalhador não reabre caminhos. | A verificação dos componentes do caminho e a abertura inicial do arquivo são etapas distintas. Diretórios modificáveis por outras identidades não são ambiente de confiança. |
| Temporários e encerramento | Área de trabalho da compactação com DeleteOnClose, Job Object com término ao fechar, limpeza de falhas e cancelamento. Teste de término forçado verificou DeleteOnClose. | Interrupção abrupta durante a pequena janela de publicação pode deixar `.unifiles-commit-*.tmp`. Temporários de união e organização também podem sobreviver a encerramentos abruptos. A proteção em repouso depende do volume e das permissões do Windows. |
| DLL hijacking | Busca nativa do processo após a entrada gerenciada limitada a System32 e pasta do aplicativo. Trabalhador usa executável absoluto, diretório conhecido e PATH restrito, removendo variáveis de instrumentação .NET. | Bootstrap do runtime e Windows precedem a entrada gerenciada. Arquivos do ZIP precisam ser extraídos em pasta confiável, com hash validado. |
| Recursos | Compactação limitada a 128 MiB, 500 páginas, 60.000 objetos, 12 revisões, orçamento de 384 MiB para leitura acumulada do histórico, 64 MiB por stream decodificado e 20 megapixels nas imagens recomprimidas. Worker único, 640 MiB de memória, 75 s de CPU de usuário e 120 s de tempo. A união impõe limite agregado de entrada e páginas. A conversão de imagens valida dimensões antes do GDI+. | União, organização e prévia não compartilham a mesma fronteira de processo da compactação. A simulação de falha verificou limites de escrita e destino inválido, sem injetar falha física de disco. |
| Privilégios e diagnósticos | A aplicação e o trabalhador usam conta padrão. O Job Object limita recursos e impede novos processos no trabalhador. O aplicativo desabilita seus diagnósticos de runtime e suprime diálogos de falhas do processo. | Job Object não rebaixa permissões de sistema de arquivos nem cria firewall. A política institucional deve tratar WER, dumps, Windows . |
| Word/DOCX | Conversão desabilitada incondicionalmente no pacote portátil; não há consulta ao Registro nem automação COM do Word. A inspeção defensiva ZIP/XML é mantida para testes. | DOCX não é um formato operacional nesta distribuição. |

Referências das APIs e do Office. [Job Objects](https://learn.microsoft.com/windows/win32/procthread/job-objects) · [Busca de DLLs](https://learn.microsoft.com/windows/win32/api/libloaderapi/nf-libloaderapi-setdefaultdlldirectories) · [Controles de privacidade Microsoft 365](https://learn.microsoft.com/deployoffice/privacy/manage-privacy-controls)

## Registro de vulnerabilidades

| Componente | Resultado da revisão |
|---|---|
| .NET e WindowsDesktop do ZIP | Versão 10.0.16 incorporada. Inclui as correções para CVE-2026-133285 e CVE-2026-128145. |
| QPDF 12.4.2 | **Fora do pacote.** GHSA-248r-xqc3-9538 e GHSA-xx67-gh88-599v corrigidos em 12.4.3. Benchmark restrito a arquivos sintéticos próprios. |
| PDFsharp 6.2.4 | MIT. A discussão de Pkcs 8.0.1 foi examinada. O manifesto para .NET 10 não resolve um NuGet independente Pkcs 8.0.1. A atualização de segurança do próprio runtime continua exigida. |
| PdfPig 0.1.16, Microsoft.Extensions 8.0.2 e 8.0.3, Windows SDK 10.0.19041.87 | Versões no manifesto e licenças no pacote. O relatório online automatizado de advisories não pôde ser concluído. A ausência de aviso na consulta documental não equivale a ausência de vulnerabilidade. |
| Windows instalado | Versão e postura de atualização são responsabilidade da estação. |

[Release notes .NET 10.0.16](https://github.com/dotnet/core/blob/main/release-notes/10.0/10.0.16/10.0.16.md) · [Avisos do QPDF](https://github.com/qpdf/qpdf/releases/tag/v12.4.3) · [Discussão Pkcs/PDFsharp](https://github.com/empira/PDFsharp/issues/415) · [SBOM da distribuição](../SBOM.cdx.json)

A redução de originais assinados usa o mesmo botão e exige confirmação específica, sem configuração externa. A reescrita estrutural continua bloqueada. O nome e o metadado identificam a cópia sem assinatura. Nenhuma marca é acrescentada às páginas. O original é verificado por SHA-256. A conversão DOCX está desabilitada na distribuição portátil.


## Cadeia de distribuição 0.6.0 (pendente de execução)

O manifesto assinado com RSA-3072/SHA-256 vincula versão, repositório, tamanho e hash do pacote operacional. A chave pública incorporada é a âncora de confiança; a chave privada é gerada na estação do publicador, protegida por DPAPI e não distribuída. O atualizador não usa tokens, rejeita downgrade, chaves divergentes, URLs não permitidas, ZIP adulterado e entradas fora do layout previsto. A instalação ocorre em pasta local de confiança, usa backups na mesma unidade e tenta restaurar a versão anterior em falhas detectadas. Interrupção abrupta ou falha física de disco pode exigir restauração manual. Não é garantia de isolamento de rede imposto pelo SO: o código documental continua sem chamadas de rede, e a política de rede deve permitir a consulta explícita apenas quando autorizada. A assinatura do manifesto não equivale a Authenticode do EXE nem impede alertas SmartScreen. Ver [Atualizações](Atualizacoes.md).
