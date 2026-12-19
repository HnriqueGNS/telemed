# Casos de teste e resultado

## Mapa de regras (resumo)

| ID | Regra | Fonte | Confiança |
|---|---|---|---|
| RN-01 | Dado de uma clínica não aparece para usuário de outra | README, filtro global `ITenantEntity` | Explícita |
| RN-02 | Médico e admin só acessam dado clínico com 2FA ativo | `Program.cs` (policy `ClinicalAccess`), `SecurityPolicies.TwoFactorRoles` | Explícita |
| RN-03 | Login, "esqueci a senha" e CPF repetido no cadastro respondem sem revelar se a conta existe | `AuthController` (mensagens neutras), `TelaAcesso.test.tsx` | Implícita |
| RN-04 | Prontuário só para os médicos que atendem o paciente | Texto da tela de prontuário, `ClinicalRecordService` | Explícita |
| RN-05 | Evolução finalizada não muda; correção só por adendo | `ClinicalRecordService`, mensagem da API | Explícita |
| RN-06 | Documento só em consulta ativa ou realizada, a partir de 15 min antes do início; assinado não é excluído, só cancelado | `DocumentErrors`, `MedicalDocumentService` | Explícita |
| RN-07 | Verificação pública mostra só metadados, sem paciente nem conteúdo | `PublicDocumentsController` | Explícita |
| RN-08 | Paciente marca entre 2 h e 60 dias de antecedência; cancela só até 24 h antes | `ScheduleService`, mensagens da API | Explícita |
| RN-09 | Desconto: valor menor que o atual e de pelo menos R$ 1,00; preço entre R$ 1,00 e R$ 100.000,00 | Mensagens da API | Explícita |
| RN-10 | Webhook só com assinatura válida da clínica | `PaymentService.HandleNotificationAsync` | Explícita |
| RN-11 | Conta desativada perde a sessão | `AppSignInManager.ValidateSecurityStampAsync` | Explícita |
| RN-12 | Código do autenticador vale uma vez | RFC 6238 §5.2 (oráculo externo) | Inferida |
| RN-13 | A volta do PSC (`signature/callback`) conclui a assinatura do médico logado | `DocumentsController.Callback`, `MedicalDocumentService.CompleteSignatureAsync` | Explícita |

## Casos executados

Situações: P = passou, F = falhou, B = bloqueado.

| ID | Regra/risco | Caso | Resultado | Situação |
|---|---|---|---|---|
| CT-001 | RN-01 | 23 rotas da clínica A com médico e admin da clínica B (leitura e escrita) | 404/403 em todas | P |
| CT-002 | RN-01 | Paciente da clínica B nas rotas `my/*` com IDs da clínica A | 404/403/400 | P |
| CT-003 | RN-01 | Paciente A2 nas consultas, documentos e sala do paciente A1 | 404 | P |
| CT-004 | RN-02 | Médico com senha certa e sem código: rotas clínicas, `/me`, `2fa/setup` | 401 | P |
| CT-005 | RN-02 | Código 2FA errado | 401 | P |
| CT-006 | RN-12 | Mesmo código TOTP em duas sessões | Antes: 200 e 200. Depois da correção: 200 e 401 | F → corrigido (BUG-002) |
| CT-007 | RN-03 | Login com e-mail inexistente × senha errada | Mesma resposta | P |
| CT-008 | RN-03 | "Esqueci a senha" com e-mail inexistente × existente | Mesma resposta (202) | P |
| CT-009 | RN-03 | Cadastro com CPF já usado | 409 neutro | P |
| CT-010 | RN-03 | Cadastro com e-mail já usado | 400 com `Email '...' is already taken.` | Achado (DR-03) |
| CT-011 | Entradas | JSON quebrado, tipos errados, corpo vazio, GUID e datas inválidos | 400/404, nunca 500 | P |
| CT-012 | Entradas | Intervalo de horários de 70 anos | 400 | P |
| CT-013 | Entradas | Senha fraca, nascimento no futuro | 400 | P |
| CT-014 | XSS | Nome `<img src=x onerror=...>` no cadastro e na lista de pacientes | Aparece como texto; nenhum `<img>` criado | P |
| CT-015 | RN-07 | Verificação pública: código inexistente, com aspas e SQL, documento assinado e cancelado | 404 / só metadados / status cancelado | P |
| CT-016 | RN-10 | Webhook sem assinatura; webhook de clínica inexistente | 401; 200 sem efeito | P |
| CT-017 | Cookie | Atributos do `telemed.auth` | HttpOnly e SameSite=Strict (Secure fora de dev, pelo código) | P |
| CT-018 | Sessão | Cookie copiado continua valendo depois do logout | Continua valendo (200) | Achado (DR-02) |
| CT-019 | CORS | Preflight de origem estranha × do front | Sem `Allow-Origin` × liberado | P |
| CT-020 | Rate limit | 12 logins seguidos do mesmo IP | 10 × 401, depois 429 | P |
| CT-021 | RN-13 | Médico logado volta do PSC por link em outro site (127.0.0.1 → localhost) | Antes: 401, página em branco. Depois do `Lax`: documento assinado | F → corrigido (BUG-001) |
| CT-022 | RN-13 | Mesmo callback aberto pela barra de endereço | Chega à API com sessão | P |
| CT-023 | RN-13 | Callback com o state de outro médico; replay do callback | Não assina | P |
| CT-024 | RN-06 | Excluir documento assinado; cancelar assinado | 409; 200 e verificação mostra cancelado | P |
| CT-025 | RN-06 | Atestado com dias negativos ou 9999, tipo inválido, receita sem itens | 400 | P |
| CT-026 | RN-05 | Adendo antes de finalizar; editar evolução finalizada; adendo vazio | 409; 409; 400 | P |
| CT-027 | RN-05 | CID inválido; texto com 10.001 caracteres | 400 | P |
| CT-028 | RN-04 | Segunda médica da mesma clínica lê o prontuário e a evolução de paciente que não atende | 404 | P |
| CT-029 | RN-08 | Desfecho "realizada" em consulta futura; desfecho inválido | 409; 400 | P |
| CT-030 | RN-08 | Paciente cancela ou remarca com menos de 24 h | 409 com orientação | P |
| CT-031 | Concorrência | 4 reservas simultâneas do mesmo horário | 1 × 201, 3 × 409 | P |
| CT-032 | RN-09 | Desconto negativo, zero, maior que o valor, int.max; método manual inválido; estorno de pendente | 400/409 | P |
| CT-033 | RN-09 | Preço negativo e preço acima do teto | 400 | P |
| CT-034 | Pagamento | Checkout de teste aprovado → cobrança paga | Pago | P |
| CT-035 | RN-11 | Médica desativada com sessão aberta | Perde a sessão em até ~1 min | P |
| CT-036 | Auditoria | `GET /api/admin/audit` com admin × médico | 200 × 403 | P |
| CT-037 | Telas | Painel, agenda, detalhes da consulta, prontuário, pacientes e médicos (perfil médico) | Sem erro de console da tela | P |
| CT-038 | Logs | Logs da API depois dos testes | Sem erros, CPF ou texto clínico | P |
| CT-039 | CSRF | Com o cookie `Lax`, formulário `POST` de outro site para `/api/auth/logout` | 401 sem cookie; sessão segue valendo | P |

## Rastreabilidade

| Regra/risco | Casos | Situação |
|---|---|---|
| RN-01 | CT-001, CT-002, CT-003 | Coberta |
| RN-02 | CT-004, CT-005 | Coberta |
| RN-03 | CT-007 a CT-010 | Coberta |
| RN-04 | CT-028 | Coberta |
| RN-05 | CT-026, CT-027 | Coberta |
| RN-06 | CT-024, CT-025 | Coberta |
| RN-07 | CT-015 | Coberta |
| RN-08 | CT-029 a CT-031 | Coberta |
| RN-09 | CT-032, CT-033 | Coberta |
| RN-10 | CT-016 | Coberta |
| RN-11 | CT-035 | Coberta |
| RN-12 | CT-006 | Coberta |
| RN-13 | CT-021 a CT-023 | Coberta |
| Sessão e cookie | CT-017, CT-018, CT-020 | Coberta |
| Telas e XSS | CT-014, CT-037 | Coberta |
