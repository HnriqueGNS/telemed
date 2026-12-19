# Plano de testes — exploratório do Telemed (back e front)

- **Alvo:** sistema inteiro. Back em `telemed` (main `555d84a`) e front em `telemed-web` (main `f0ae0f0`).
- **Branch de trabalho:** `fix/qa-exploratorio` nos dois repositórios.
- **Data:** 18/12/2026.

## Escopo

Entra no escopo:
- autenticação: cadastro, login, 2FA, convites, redefinição de senha e sessão;
- isolamento entre clínicas e entre pacientes;
- autorização por perfil;
- agenda e consultas;
- prontuário: evolução, adendos e resumo;
- documentos: receita, atestado e pedido de exame, com assinatura de teste e verificação pública;
- cobranças com o gateway de teste e o webhook;
- cabeçalhos de segurança, CORS, cookie e rate limit;
- telas do médico.

Fica fora:
- **Mercado Pago e PSC reais:** precisam de credenciais de homologação.
- **Vídeo (LiveKit) com câmera:** o pane do navegador não tem câmera.
- **E-mail SMTP:** em dev os e-mails vão para arquivo.
- **Build de produção atrás do Caddy/nginx:** a CSP do nginx não foi exercitada.
- **Pedidos do titular (LGPD):** cobertos só pela suíte automatizada.
- **Desempenho e carga:** não é permitido negar serviço.

## Riscos

| Área | Risco |
|---|---|
| Isolamento por clínica (`ClinicId`) e por paciente | Alto |
| Autenticação, 2FA e sessão | Alto |
| Prontuário e documentos assinados | Alto |
| Cobranças, estornos e webhook | Alto |
| Agenda: janelas, concorrência e estados | Médio |
| Entradas inválidas e mensagens de erro | Médio |
| Telas: escape de HTML e erros no console | Médio |

## Ambiente e dados

- Postgres 16 e LiveKit pelo `docker compose` local.
- Migrations aplicadas só no banco local.
- API em `http://localhost:5142` (Development) e front pelo Vite em `http://localhost:5173`.
- Dados fictícios:
  - Clínica A (demo) e Clínica B, criada pelo comando `criar-clinica`.
  - Em cada clínica: admin e médico com 2FA, e pacientes cadastrados pela tela de cadastro (CPFs válidos de exemplo).
  - Na clínica A, uma segunda médica.
- Cliente de teste em Python, com cookies e TOTP, fora do repositório.

## Critérios

- **Entrada:** build verde, `/health` ok.
- **Saída:**
  - todos os casos de risco alto executados;
  - vulnerabilidade confirmada corrigida, com teste;
  - decisões pendentes levadas ao usuário.
