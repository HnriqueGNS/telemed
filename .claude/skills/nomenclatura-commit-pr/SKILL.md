---
name: nomenclatura-commit-pr
description: Padrão obrigatório de título e descrição para todo commit e todo pull request no projeto Telemed, no formato "aaaa/mm - release/<nº> - <correção>". Use sempre antes de rodar git commit, gh pr create ou gh pr edit, ou ao escrever/atualizar a mensagem de um commit ou o título e a descrição de um PR, mesmo que o pedido não mencione nomenclatura.
---

# Nomenclatura de commits e pull requests

Todo commit e todo pull request deste repositório usam o mesmo padrão de título e
trazem uma descrição do que foi feito.

## Formato do título

```
aaaa/mm - release/<nº da release> - <correção realizada>
```

- `aaaa/mm`: ano e mês atuais, com quatro e dois dígitos (ex.: `2026/12`). Use a
  data de hoje, não a do último commit.
- `release/<nº>`: número da release, um inteiro de 5 dígitos criado por você
  (ex.: `release/57893`). Veja abaixo como gerar e reaproveitar.
- `<correção realizada>`: frase curta, em português, no imperativo ou descritiva,
  dizendo o que mudou (ex.: `Corrige roadmap da Etapa 2 no README`). Sem ponto final.

Os separadores são exatamente ` - ` (espaço, hífen, espaço).

Exemplo: `2026/12 - release/57893 - Corrige roadmap da Etapa 2 no README`

## Número da release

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

## Commit

- Primeira linha: o título no formato acima.
- Linha em branco e, em seguida, o corpo: o que foi feito e por quê, em tópicos curtos
  ou um parágrafo. Mencione arquivos ou áreas afetadas quando ajudar.
- Mantenha no fim as linhas de atribuição (`Co-Authored-By: ...`) que o ambiente pedir.

Exemplo:

```
2026/12 - release/57893 - Corrige roadmap da Etapa 2 no README

- Desmarca a Etapa 2 e a divide em subitens.
- Marca registro/login, 2FA e criptografia; auditoria e consentimento ficam pendentes,
  pois ainda não existem no código.
```

## Pull request

- Título: o mesmo padrão, com o mesmo número de release dos commits da branch.
  Se a branch tiver vários commits, o título resume a mudança como um todo.
- Descrição: sempre preenchida, com as seções:
  - **Contexto**: o problema ou pedido.
  - **O que foi feito**: as mudanças realizadas.
  - **Verificações**: comandos executados e resultados reais (ou por que não se
    aplicam).
  - **Impacto/risco** e **Pendências**.
- Ao atualizar um PR existente, ajuste título e descrição para refletirem o estado
  atual (`gh pr edit --title ... --body ...`).

## Regras

- Não coloque dados de pacientes, dados de saúde, credenciais ou conteúdo de `.env`
  em títulos ou descrições.
- O nome da branch não muda com este padrão (continua `feature/...`, `fix/...` ou
  `chore/...`).
