# Atualizações do UniFiles

## Decisão de projeto

O motor de PDFs da versão 0.5.4 foi preservado. O atualizador está separado: somente a ação explícita **Ajuda → Verificar atualizações…** faz requisições. Nenhuma fila, nome de arquivo, diagnóstico ou documento participa dessas requisições. Não há verificação automática, serviço em segundo plano ou telemetria. A aplicação continua portátil e funciona sem internet. A exceção de rede é a atualização, não o processamento documental. A conexão envolve dados usuais de rede (por exemplo, IP). A autorização institucional para esse tráfego e para a publicação no GitHub ainda deve ser confirmada.

O repositório configurado é `arturcarletto/UniFiles`. O conector informou que está privado e vazio. Releases de repositório privado não são acessíveis anonimamente. Enquanto permanecer privado, não haverá atualização anônima. Não embuta tokens nem exija login dos operadores. Se o código não puder ser público, escolha um repositório público exclusivamente para releases e altere a constante `Repository` e o script de publicação de forma coordenada antes de distribuir a primeira versão. Não mova o repositório de releases sem planejar uma transição dos clientes.

## Primeira preparação (publicador, Windows)

1. Mantenha a pasta existente de dependências `nuget-offline`. Extraia o ZIP de fonte na raiz do projeto.
2. Execute `./Initialize-UpdateKey.ps1` **uma vez**. A chave pública `src/UniFiles/UpdatePublicKey.xml` deve acompanhar o código; a chave privada é armazenada em `%LOCALAPPDATA%/UniFilesPublisher/release-key.dpapi`, protegida pelo usuário Windows via DPAPI. Não a coloque no Git, não a envie por chat, não a copie para outros usuários. Esse modelo local exige preservar o perfil do publicador e preparar custódia/recuperação institucional antes de liberar. A perda da chave exige redistribuição manual de um EXE com nova chave pública. Não gere uma nova chave a cada release.
3. Execute `./Build-UniFiles.ps1` em uma sessão interativa de Windows. O script exige a chave pública e os quatro pacotes NuGet locais e executa os testes existentes e novos. Se houver falha, não publique.
4. Execute `./Publish-Release.ps1` (sem `-Publish`). O script verifica o ZIP, os hashes dos relatórios, o SBOM, a versão e a chave pública do executável, assina o manifesto localmente e prepara `UniFiles-update.json` e `UniFiles-update.sig`. Nenhum upload nesta etapa.
5. Revise o conteúdo e histórico antes de enviar o código. Não publique documentos, relatórios reais, caches, binários, chaves ou dados institucionais. O `.gitignore` exclui produtos de build, mas não substitui revisão. A titularidade e a licença do projeto precisam de autorização; nenhuma licença nova do próprio UniFiles foi escolhida automaticamente.

## GitHub e publicação

Na raiz, com Git instalado e autenticado, para um repositório local novo e o remoto vazio:

```powershell
git init -b main
git remote add origin https://github.com/arturcarletto/UniFiles.git
git add -- .gitignore global.json README.md LEIA-ME.txt Build-UniFiles.ps1 Initialize-UpdateKey.ps1 Publish-Release.ps1 package.ps1 package-technical.ps1 publish.cmd src tests exemplos licenses docs
git diff --cached --stat
git diff --cached --name-only
# Revise todo o conteúdo preparado e o histórico antes de enviar.
git commit -m "UniFiles 0.6.0: portable signed updates"
git push -u origin main
git tag v0.6.0
git push origin v0.6.0
```

Se já houver repositório local, não reinicialize nem troque remotes às cegas. Revise `git status`, `git remote -v` e o histórico. Não use `git add .` indiscriminadamente. O código pode ser versionado no repositório privado enquanto a distribuição pública não for autorizada.

Depois da autorização para releases públicas e da validação do atualizador, publique os assets gerados. Com GitHub CLI instalado **somente na estação de desenvolvimento** e autenticado via `gh auth login`, execute `./Publish-Release.ps1 -Publish`. O script recusa repositório privado e exige a tag existente no remoto. Alternativamente, crie manualmente uma release estável `v0.6.0` no GitHub e anexe:

- `UniFiles-Windows.zip`
- `UniFiles-update.json`
- `UniFiles-update.sig`
- `UniFiles-Windows.zip.sha256` (verificação manual)

Nunca publique o pacote técnico, logs ou chaves privadas como assets públicos. Ative releases imutáveis e MFA na conta publicadora se disponíveis. Não sobrescreva assets de releases anteriores. Para cada nova versão, incremente `<Version>` no projeto (3 componentes), faça a build, revise e versione o código, crie/push da tag e prepare/publique a release assinada. Usuários antigos da 0.5.4 precisam receber manualmente a primeira versão com atualizador.

## Validação obrigatória antes da liberação

A compilação, os testes e a instalação real precisam ocorrer em Windows x64. Para um teste completo, prepare duas versões crescentes assinadas com a mesma chave (por exemplo 0.6.0 e 0.6.1), em cópias isoladas; guarde o ZIP antigo e os assets da nova. Teste em pasta local descartável, com conta padrão, exclusivamente com documentos sintéticos. O script `tests/Validate-UpdateInstall.ps1 -OldZip <ZIP-antigo> -NewZip <ZIP-novo> -Manifest <JSON-novo> -Signature <SIG-nova>` testa a troca real offline, o reinício, a versão, o hash e a limpeza. Mantenha o `.sha256` validado ao lado do ZIP antigo. Ele usa os EXEs reais localmente preparados e não substitui a validação da consulta/download no GitHub. Valide a consulta, confirmação, download, cancelamento, versão igual, rede indisponível, adulteração, substituição, reinício e preservação de arquivos alheios. Verifique que o novo executável realmente abre e corresponde ao SHA-256 da release. Execute também captura de rede durante todas as operações PDF sem abrir a opção de atualização.

## Segurança e recuperação

O manifesto JSON é assinado com RSA-3072, SHA-256 e PKCS#1 v1.5; a verificação usa uma chave pública incorporada. O manifesto vincula schema, repositório, versão, nome do ZIP, comprimento e SHA-256. O cliente verifica assinatura antes de aceitar a versão, usa HTTPS com redirecionamentos limitados, impõe limites de download e extração, exige a versão maior que a instalada e rejeita entradas inesperadas. O helper é uma cópia do executável atual, e verifica novamente assinatura e ZIP. Não executa scripts da internet. Antes da substituição valida a versão, runtime e a mesma chave pública do novo EXE. A substituição usa backup por arquivo na mesma unidade; o EXE é trocado por último. A versão nova precisa sinalizar abertura da janela. Em falhas detectadas, tenta restaurar os arquivos originais. Em sucesso, a nova versão remove a área temporária após o helper finalizar.

A instalação deve ficar em uma pasta local confiável, gravável pelo operador e não sincronizada. Não abra o EXE diretamente dentro do ZIP. A atualização não exige administrador, mas pode falhar em pastas sem permissão ou sistemas de arquivos que não suportam `File.Replace`. Caso haja falha abrupta, preserve a pasta `.unifiles-update-<id>` e seus backups; a TI pode restaurar o ZIP anterior ou os arquivos do subdiretório `backup`, com todos os processos UniFiles fechados. Não há garantia de rollback automático após falta de energia. Não é assinatura Authenticode do executável: SmartScreen e regras de execução do Windows permanecem aplicáveis.
