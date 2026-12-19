# Achados

- **Ambiente:** local, Development.
- **Versões:** telemed `555d84a` e telemed-web `f0ae0f0`, branch `fix/qa-exploratorio`.
- **Dados:** só fictícios.

## BUG-001 — Volta do certificador (PSC) não conclui a assinatura: cookie `SameSite=Strict` não vai

- **Categoria:** bug confirmado.
- **Severidade:** S2. **Prioridade:** P1 antes de ligar o PSC real.
- **Status:** **corrigido e verificado** com a opção A, escolhida pelo usuário.
- **Regra:** RN-13. `GET /api/documents/signature/callback` é a `redirect_uri` do PSC e exige o médico logado (`[Authorize(Roles = Doctor, Policy = ClinicalAccess)]`). O serviço também procura a sessão de assinatura pelo usuário logado.

**Pré-condições:** médico logado no front (`localhost:5173`), com 2FA.

**Passos:**
1. Abrir uma página de outro site (no teste, `http://127.0.0.1:5198/pagina`, que imita a tela do PSC).
2. Clicar no link que volta para `http://localhost:5173/api/documents/signature/callback?code=...&state=...`. O mesmo vale se a página do PSC responder 302 para esse endereço.

**Esperado:** a API recebe a sessão do médico e conclui ou recusa a assinatura, voltando ao prontuário.

**Obtido:**
- A API responde **401** e o navegador mostra uma página em branco.
- Pela barra de endereço, a mesma URL chega à API com a sessão e vai para `/painel?assinatura=falhou`, porque code e state eram de mentira.
- A diferença é o SameSite: numa navegação iniciada em outro site, o navegador não envia cookie `Strict`.

**Evidência:** status 401 registrado pelo navegador do app na URL do callback depois do clique em `127.0.0.1`. Em dev o fluxo funciona porque o `dev-authorize` é do mesmo site.

**Causa:** `o.Cookie.SameSite = SameSiteMode.Strict` (`src/telemed.Api/Program.cs:118`) combinado com uma `redirect_uri` que é uma rota da API com `[Authorize]`.

**Impacto:** com um PSC real (outro domínio), nenhum documento é assinado. O médico vê uma página em branco e o documento fica pendente.

**Opções avaliadas:**
- **A)** Trocar o cookie para `SameSite=Lax`. É uma linha. O Lax ainda bloqueia POST, PUT e DELETE vindos de outro site, mas passa a enviar o cookie em GETs de navegação. Os GETs com efeito são o próprio callback (protegido pelo state, de uso único), os downloads de PDF (só geram auditoria) e os endpoints `dev-*` (só em dev).
- **B)** Manter o `Strict` e mudar a `redirect_uri` para uma tela do front, por exemplo `/assinatura/retorno`. A tela envia code e state por `POST` para a API; esse fetch é do mesmo site, então o cookie vai. Mexe nos dois repositórios e no cadastro da URL no PSC.

**Correção aplicada (A):**
- `src/telemed.Api/Program.cs`: `o.Cookie.SameSite = SameSiteMode.Lax`, com comentário do motivo.
- `telemed-web/README.md`: a descrição do cookie passou a dizer `SameSite=Lax`.

**Teste:** `ApiSecurityTests.Cookie_de_sessao_e_Lax_para_a_volta_do_certificador_chegar_logada`. Falhou com o `Strict` (sub-string `samesite=lax` não encontrada) e passa depois.

**Reteste no navegador:**
- O médico logado criou um pedido de exame e voltou ao callback por um link em outro site (`127.0.0.1:5197`), com o code e o state verdadeiros do assinador de teste.
- Resultado: prontuário com "Documento assinado. O paciente já pode baixá-lo na conta".
- Para conferir o outro lado, um formulário `POST` de outro site (`127.0.0.1:5196`) para `/api/auth/logout` chegou sem cookie (401), e a sessão do médico continuou valendo (`/me` 200).

## BUG-002 — Código do autenticador (TOTP) aceito mais de uma vez

- **Categoria:** vulnerabilidade.
- **Severidade:** S3 (exige saber a senha e ver o código dentro de ~2 min). **Prioridade:** P2.
- **Status:** **corrigido e verificado.**
- **Regra:** RN-12. RFC 6238 §5.2: depois de validar um código, o verificador não pode aceitar o mesmo código de novo.

**Passos:**
1. Sessão 1: login com senha, depois `login-2fa` com o código atual.
2. Sessão 2, no mesmo intervalo: login com senha e `login-2fa` com o mesmo código.

**Esperado:** sessão 2 recusada (401).

**Obtido antes:** 200 nas duas. O `AuthenticatorTokenProvider` do Identity aceita qualquer código da janela de ±90 s, quantas vezes vier.

**Correção:**
- `src/telemed.Infrastructure/Identity/SingleUseAuthenticatorTokenProvider.cs`: depois da validação do Identity, guarda os códigos aceitos nos últimos 5 minutos (token da conta em `AspNetUserTokens`) e recusa o repetido. Se dois pedidos com o mesmo código chegarem juntos, o concurrency stamp da conta recusa a segunda gravação.
- `src/telemed.Api/Program.cs`: registra o provedor no lugar do autenticador padrão.
- Vale para o login, para a ativação e para a desativação do 2FA.

**Teste:** `TwoFactorFlowTests.O_mesmo_codigo_do_autenticador_nao_vale_em_outra_sessao`. Falhou antes (esperado 401, veio 200) e passa depois.

**Testes ajustados:** dois testes antigos entravam logo depois de ativar o 2FA usando o mesmo código da ativação, que é justamente o caso que agora é recusado. Passaram a usar o código do intervalo seguinte.

**Reteste manual na API:** mesmo código em duas sessões deu 200 e 401. O código seguinte, na segunda sessão, deu 200.

## Defeitos de requisito (perguntas para o usuário)

### DR-01 — Perfil Recepção existe, mas não há como criar recepcionista

O perfil `Reception` aparece nas permissões de agenda, pacientes, médicos e cobranças. Porém nenhum fluxo cria um usuário com esse perfil: só existem convite de admin pelo operador, de médico pelo admin e de paciente. O convite de paciente diz "peça um novo convite à recepção".

**Pergunta:** a recepção vai existir (convite pelo admin)? Ou o admin faz esse papel e o perfil pode sair?

### DR-02 — Logout não encerra a sessão no servidor

Um cookie copiado antes do logout continua valendo, até expirar em 30 min de inatividade (CT-018). O `SignOutAsync` só apaga o cookie do navegador. OWASP WSTG-SESS-06 recomenda invalidar no servidor.

**Opções:**
- trocar o security stamp no logout: derruba **todas** as sessões da pessoa, em até 1 min;
- guardar as sessões no servidor (`ITicketStore`) e apagar só a atual.

**Pergunta:** qual comportamento a clínica quer?

### DR-03 — Cadastro revela que o e-mail já tem conta

`POST /api/auth/register` com e-mail existente devolve `Username '...' is already taken.` (em inglês). O front troca por uma mensagem neutra, mas a API responde assim a qualquer um. Login e "esqueci a senha" são neutros; o CPF repetido também.

**Opções:**
- devolver a mesma mensagem neutra do CPF: esconde qual campo, mas ainda mostra que "algo" existe;
- sempre responder 201 e mandar um e-mail para a conta existente: esconde de vez, mas muda o fluxo.

**Pergunta:** qual nível de sigilo a clínica quer no cadastro?

## Comportamento esperado (não é bug)

- **Webhook de clínica inexistente responde 200:** é proposital, para o Mercado Pago não reenviar (`HandleNotificationAsync`).
- **`dev-checkout` aprova o checkout de outro paciente se tiver o id:** o gateway de teste só existe em Development/Testing (`PaymentServiceCollectionExtensions`); em produção o checkout é o do Mercado Pago.
- **OpenAPI acessível:** só em Development (`Program.cs`).
- **Médico vê a lista de pacientes da clínica, com CPF mascarado:** está na regra de perfis (`StaffRoles` inclui o médico). O prontuário continua restrito a quem atende.
- **`X-Forwarded-For` aceito de chamadas locais:** é o padrão do ASP.NET, que confia em loopback. Em produção valem os proxies configurados em `ForwardedHeaders`.

## Melhorias sugeridas

- **M-01:** `GET .../payment` de consulta inexistente responde 204 em vez de 404. Não vaza nada (o mesmo vale para id aleatório), mas é inconsistente com o resto da API.
- **M-02:** o selo de alerta "Alergias" aparece no prontuário mesmo quando o texto é "Nenhuma".
- **M-03:** a mensagem de CID inválido no atestado fala em "A00 ou A00.0", mas a regra aceita "A00.00", como na evolução.
- **M-04:** os erros do Identity no cadastro vêm em inglês. O front esconde, mas um `IdentityErrorDescriber` em português deixa a API coerente.
