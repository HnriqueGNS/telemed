# Spec: médicos e dados da clínica (Etapa 3)

Status: decisões aprovadas em 2026-12-15. API nesta entrega; as telas (abas Médicos e Clínica de `/cadastros`) vêm no PR seguinte do telemed-web.

Protótipo (padrão "Equilibrada"): abas **Médicos** e **Clínica** da tela "Pacientes e médicos" em https://claude.ai/artifact/SkqxU1rg6GN8d4mrzjqEnm.

## Decisões

| # | Tema | Decisão |
|---|---|---|
| 1 | Quem cadastra médicos | **Recepção e admin** cadastram, corrigem e enviam o convite. O médico só consulta a lista. |
| 2 | CRM/UF único | **Por clínica**: o mesmo CRM/UF pode existir em outra clínica da plataforma, mas não se repete dentro da mesma. |
| 3 | Desativar e reativar | **Só o admin**. Desativar tira o acesso (as sessões caem em até 1 minuto, pela revalidação do security stamp) e invalida o convite pendente. O registro, a senha, o 2FA e a auditoria ficam; reativar devolve o acesso. |
| 4 | Dados da clínica | **Só o admin** altera: nome (obrigatório), CNPJ (opcional, validado) e endereço de atendimento presencial (opcional). A equipe consulta. |

Regras derivadas, seguindo as do paciente:

- **Convite:** pessoal, 7 dias, uso único (o mesmo provedor do paciente). O e-mail leva só o link e avisa que o 2FA é obrigatório.
- **Primeiro acesso do médico:** cria a senha pelo link. Não aceita os termos do paciente. Ao entrar, configura o 2FA antes de ver qualquer dado clínico (política `ClinicalAccess`, que já existia).
- **E-mail:** só muda enquanto o convite estiver pendente; a troca invalida o convite anterior.
- **CRM:** só dígitos, de 1 a 7, sem zeros à esquerda (`00123` e `123` são o mesmo registro). UF entre as 27 do país.
- **Especialidade:** texto de 3 a 80 caracteres; a tela oferece uma lista.
- **Não desativa por aqui:** a própria conta, nem uma conta que também tenha o perfil Admin.

## API

| Rota | Quem | O quê |
|---|---|---|
| `GET /api/doctors` | equipe | Lista por nome, com `access`: `invited`, `twofa_pending`, `active`, `deactivated`. |
| `GET /api/doctors/{id}` | equipe | Um médico. |
| `POST /api/doctors` | recepção, admin | Cadastra (201); `sendInvite` (padrão true) envia o convite. Erros com `field`: `fullName`, `crm`, `crmState`, `specialty` (400), CRM ou e-mail repetidos (409). |
| `PUT /api/doctors/{id}` | recepção, admin | Corrige. `email` vazio mantém o atual; 409 se o acesso já foi criado. |
| `POST /api/doctors/{id}/invite` | recepção, admin | Reenvia (202). 409 se já criou o acesso ou está desativado. |
| `POST /api/doctors/{id}/deactivate` e `/reactivate` | admin | Desativa ou reativa (200 com o médico). |
| `GET /api/clinic` | equipe | Nome, CNPJ formatado, endereço e contagens (médicos ativos, pacientes). |
| `PUT /api/clinic` | admin | Altera. Erros com `field`: `name`, `cnpj`, `address`. |
| `POST /api/auth/invite/check` | público | Agora devolve `kind`: `patient` ou `doctor`. |
| `POST /api/auth/invite/accept` | público | `termsVersion` passa a ser opcional; continua obrigatório para o paciente. |

Auditoria: `doctor.created`, `doctor.updated` (campos alterados, sem valores), `doctor.deactivated`, `doctor.reactivated`, `clinic.updated` (campos alterados, sem valores), além de `auth.invite_sent` e `auth.invite_accepted`.

Banco: migration `DoctorsAndClinicAddress` troca o índice único de `(Crm, CrmState)` por `(ClinicId, Crm, CrmState)`, cria o índice único em `Doctors.UserId` e acrescenta `Clinics.Address`. O `Down` volta ao índice global e falha se o mesmo CRM/UF já existir em duas clínicas.

## Fora de escopo e pendências

- **Médico em duas clínicas:** o CRM pode se repetir entre clínicas, mas o e-mail de login continua único na plataforma; o mesmo médico precisa de um e-mail por clínica até existir conta com várias clínicas.
- **Admin que também é médico:** cadastrar a própria conta como médico ainda não existe (o e-mail já está em uso); a conta com os dois perfis não é desativada por esta tela.
- **Lembrete para ativar o 2FA** (botão do protótipo): não entra; o 2FA é cobrado no primeiro login.
- **Consultas na semana** por médico: depende da agenda (Etapa 4).
- **Validação do CRM no conselho (CFM):** não há integração; o número é conferido só no formato.
- **Termo de confidencialidade da equipe:** não definido; o médico não aceita os termos do paciente.
