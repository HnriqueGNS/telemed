# Relatório — testes exploratórios do Telemed (18/12/2026)

## Veredito

**Aprovado com ressalvas.**

O isolamento entre clínicas e entre pacientes, a autorização por perfil, o 2FA, as validações de entrada e as regras de prontuário, documentos, agenda e cobrança resistiram a todos os casos executados.

Os dois bugs encontrados foram corrigidos: a volta do PSC (BUG-001, com cookie `SameSite=Lax`) e o reuso do código TOTP (BUG-002).

Ressalva: três perguntas de regra continuam abertas (perfil Recepção, logout e sigilo do cadastro).

Esta análise não afirma conformidade com a LGPD nem prontidão para produção.

## Escopo e ambiente

- **Versões:** back `555d84a`, front `f0ae0f0`, branch `fix/qa-exploratorio`.
- **Ambiente:** local, Development, Postgres 16 e LiveKit no Docker, só dados fictícios.
- **Fora do escopo:** Mercado Pago e PSC reais, vídeo com câmera, SMTP, build de produção atrás de Caddy/nginx e carga. Detalhes em `plano.md`.

## Cobertura

- 13 regras mapeadas, todas com caso executado.
- 39 casos: 37 passaram e 2 falharam; os dois foram corrigidos e retestados.
  - CT-006: TOTP.
  - CT-021: callback do PSC.
- Análise estática:
  - `dotnet list package --vulnerable`: nenhum pacote vulnerável.
  - `npm audit`: 0.
  - Sem SQL cru.
  - No front: sem `dangerouslySetInnerHTML`, `innerHTML`, `eval` ou `localStorage`.
  - Links externos com `noopener`.

## Achados

| ID | Título | Categoria | Severidade | Status |
|---|---|---|---|---|
| BUG-001 | Volta do PSC não conclui a assinatura (`SameSite=Strict`) | Bug | S2 | Corrigido e verificado (opção A: `Lax`) |
| BUG-002 | Código TOTP aceito mais de uma vez | Vulnerabilidade | S3 | Corrigido e verificado |
| DR-01 | Perfil Recepção sem fluxo de criação | Defeito de requisito | — | Pergunta |
| DR-02 | Logout não encerra a sessão no servidor | Defeito de requisito | — | Pergunta |
| DR-03 | Cadastro revela e-mail já usado | Defeito de requisito | — | Pergunta |

Também foram registrados:
- quatro melhorias (M-01 a M-04);
- cinco comportamentos esperados, com a regra que os justifica.

Detalhes em `bugs.md`.

## Correções e testes

Arquivos:
- `src/telemed.Infrastructure/Identity/SingleUseAuthenticatorTokenProvider.cs` (novo);
- `src/telemed.Api/Program.cs`: registro do provedor e cookie `SameSite=Lax`;
- `telemed-web/README.md`: descrição do cookie;
- testes:
  - um novo em `TwoFactorFlowTests` e um novo em `ApiSecurityTests`;
  - dois ajustados (`TwoFactorFlowTests` e `DoctorTests`), que reaproveitavam o código da ativação no login.

Regressão:
- `dotnet build telemed.slnx`: 0 avisos, 0 erros.
- `dotnet test telemed.slnx`: 109 aprovados (39 Infrastructure e 70 Api), 0 falhas.
- Reteste manual:
  - código TOTP repetido recusado e o seguinte aceito;
  - assinatura concluída pela volta vinda de outro site;
  - POST de outro site sem cookie;
  - logs sem erros e sem dados sensíveis.
- Front: só o README mudou, por isso não rodei de novo lint, testes e build.

## Riscos residuais e recomendações

1. Na homologação do PSC, repetir a volta com o provedor real.
2. Responder DR-01, DR-02 e DR-03.
3. Exercitar a CSP do nginx (`style-src 'self'`) com o build de produção e a sala de vídeo. Componentes com estilo inline podem quebrar.
4. Homologar Mercado Pago e PSC com credenciais de teste: os dois têm `TODO: homologar`.
