---
name: git-process
description: Processo obrigatório antes de todo commit, push e pull request no projeto Telemed. Primeiro valida a mudança (compilação, testes automatizados e testes exploratórios na API local) e só então faz commit e push, com título e descrição no formato "aaaa/mm - release/<nº> - <correção>". Use sempre antes de rodar git commit, git push, gh pr create ou gh pr edit, ou ao escrever a mensagem de um commit ou o título e a descrição de um PR, mesmo que o pedido não mencione testes ou nomenclatura.
---

# Processo de Git: validar, commitar, enviar e abrir PR

Siga as etapas na ordem. **Não faça commit nem push enquanto a etapa 1 não
estiver verde.** Se algo falhar, corrija e repita a validação; se não for possível
corrigir, pare e relate ao usuário o que falhou, com a saída real.

## 1. Validar a mudança

### 1.1 Revisar o diff

```bash
git status -s
git diff
git diff --cached
```

Confira se só há arquivos desta tarefa. Não inclua `.env`, credenciais, dados de
pacientes ou mudanças preexistentes de outra tarefa. Nunca leia nem imprima o
conteúdo de `.env`.

### 1.2 Compilar

```bash
dotnet build telemed.slnx
```

Deve terminar com `0 Erro(s)` (ou `0 Error(s)` em ambiente em inglês). Trate avisos novos introduzidos pela mudança como
algo a corrigir ou, no mínimo, relatar.

### 1.3 Testes automatizados

```bash
dotnet test telemed.slnx
```

Todos os testes devem passar. Os testes atuais usam SQLite em memória e não
precisam do Docker. Se a mudança altera comportamento, adicione ou ajuste testes em
`tests/` que cubram o caso novo, incluindo o isolamento por `ClinicId` quando a
mudança tocar dados de clínica.

Se o repositório ganhar um frontend em `web/`, rode também os scripts que existirem
no `package.json` (por exemplo `npm run build`, `npm run lint`, `npm test`).

### 1.4 Testes exploratórios

Necessários quando a mudança afeta comportamento em execução (API, autenticação,
persistência, middleware, configuração). Podem ser pulados apenas para mudanças só
em documentação ou em arquivos do Claude Code; registre o motivo no PR.

1. Suba o banco local e aplique as migrations **somente no banco local**:
   ```bash
   docker compose up -d
   dotnet ef database update --project src/telemed.Infrastructure --startup-project src/telemed.Api
   ```
   Nunca aplique migrations em banco remoto ou de produção.
2. Suba a API em segundo plano:
   ```bash
   dotnet run --project src/telemed.Api
   ```
   Ela responde em `http://localhost:5142`.
3. Confira a saúde: `curl -s http://localhost:5142/health`.
4. Exercite os endpoints e fluxos tocados pela mudança com `curl` (ou com o
   navegador, se houver tela): o caminho feliz, entradas inválidas, usuário sem
   autenticação, usuário de outra clínica (não pode ver nem alterar dados alheios)
   e, quando houver, o fluxo de 2FA. Use apenas dados fictícios de teste.
5. Confira os logs da API: não devem conter erros novos nem dados de saúde, CPF ou
   outros dados sensíveis.
6. Pare a API ao terminar. Deixe o Docker como estava antes (se você o subiu, pode
   parar com `docker compose stop`).

Anote os comandos executados e os resultados reais; eles vão para a descrição do
PR.

## 2. Título no padrão

```
aaaa/mm - release/<nº da release> - <correção realizada>
```

- `aaaa/mm`: ano e mês atuais, com quatro e dois dígitos (ex.: `2026/12`). Use a
  data de hoje, não a do último commit.
- `release/<nº>`: número da release, um inteiro de 5 dígitos criado por você
  (ex.: `release/57893`).
- `<correção realizada>`: frase curta, em português, dizendo o que mudou
  (ex.: `Corrige roadmap da Etapa 2 no README`). Sem ponto final.

Os separadores são exatamente ` - ` (espaço, hífen, espaço).

Exemplo: `2026/12 - release/57893 - Corrige roadmap da Etapa 2 no README`

### Número da release

Uma tarefa (uma branch) tem um único número de release, compartilhado por todos os
seus commits e pelo seu PR.

1. Se a branch atual já tem commits ou um PR com `release/<nº>` no título, reutilize
   esse número:
   ```bash
   git log <branch-base>..HEAD --format=%s | grep -oE 'release/[0-9]+' | head -1
   gh pr view --json title --jq .title 2>/dev/null
   ```
2. Caso contrário, gere um número novo de 5 dígitos (10000–99999) e confirme que ele
   ainda não aparece no histórico:
   ```bash
   n=$(( (RANDOM * 32768 + RANDOM) % 90000 + 10000 ))
   git log --all --format=%s | grep -q "release/$n\b" && echo "repetido, gere outro" || echo "$n"
   ```
3. Informe o número escolhido ao usuário no relatório final.

## 3. Commit

- Primeira linha: o título no formato acima.
- Linha em branco e, em seguida, o corpo: o que foi feito e por quê, em tópicos curtos
  ou um parágrafo. Mencione arquivos ou áreas afetadas quando ajudar.
- Não inclua linhas de atribuição ao Claude: nada de `Co-Authored-By: Claude ...` no
  commit nem `Generated with Claude Code` no PR. O Claude não deve aparecer como
  contribuidor do repositório.
- Adicione somente os arquivos desta tarefa (`git add <arquivos>`, não `git add .`).

Exemplo:

```
2026/12 - release/57893 - Corrige roadmap da Etapa 2 no README

- Desmarca a Etapa 2 e a divide em subitens.
- Marca registro/login, 2FA e criptografia; auditoria e consentimento ficam pendentes,
  pois ainda não existem no código.
```

## 4. Push

```bash
git push -u origin <branch>
```

Push normal apenas: nunca force push, nunca push direto na branch-base (`main`) e
nunca reescreva histórico compartilhado.

## 5. Pull request

- Título: o mesmo padrão, com o mesmo número de release dos commits da branch.
  Se a branch tiver vários commits, o título resume a mudança como um todo.
- Descrição: sempre preenchida, com as seções:
  - **Contexto**: o problema ou pedido.
  - **O que foi feito**: as mudanças realizadas.
  - **Verificações**: build, testes e testes exploratórios executados, com os
    resultados reais (ou por que não se aplicam).
  - **Impacto/risco** e **Pendências**.
- Ao atualizar um PR existente, ajuste título e descrição para refletirem o estado
  atual (`gh pr edit --title ... --body ...`).
- Não declare checks de CI aprovados sem consultar o resultado.

## Regras

- Não coloque dados de pacientes, dados de saúde, credenciais ou conteúdo de `.env`
  em títulos, descrições, testes ou logs.
- O nome da branch não muda com este padrão (continua `feature/...`, `fix/...` ou
  `chore/...`).
- Não faça merge, deploy ou release sem pedido explícito.
