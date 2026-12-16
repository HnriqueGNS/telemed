# Agenda e agendamento (Etapa 4)

Status: decisões aprovadas em 2026-12-16. Parte 1 (API e telas da equipe) em desenvolvimento; parte 2 (telas do paciente e Painel) a seguir.

Complementa as decisões 1 a 5 de [telas-do-paciente.md](telas-do-paciente.md), que continuam valendo.

## Decisões

| # | Tema | Decisão |
|---|---|---|
| 1 | Horários livres | Cada médico tem uma **grade semanal** (um ou mais intervalos por dia da semana) e **bloqueios de datas** (férias, folga). Recepção e admin editam; o médico consulta. |
| 2 | Duração e tipos | **Duração por médico** (15, 20, 30, 45 ou 60 min; padrão 30) e quais tipos atende: teleconsulta, presencial ou os dois. |
| 3 | Depois do horário | Nova situação **faltou**. A partir do início da consulta, o médico (só nas dele), a recepção e o admin marcam **Realizada** ou **Faltou**. |
| 4 | Limites do paciente | O paciente agenda de **2 h até 60 dias** à frente e tem no máximo **3 consultas futuras**. A recepção não tem esses limites, mas não marca no passado. |
| 5 | Fuso | Os horários da grade valem no fuso de Brasília (`America/Sao_Paulo`) para todas as clínicas; o banco guarda UTC. |

## Regras

- **Situações:** aguardando confirmação, confirmada, realizada, faltou, cancelada.
  - Marcada pelo paciente: nasce **confirmada**. Marcada ou remarcada pela clínica: **aguardando confirmação** do paciente, que recebe um e-mail.
  - Remarcar pelo paciente mantém **confirmada**.
- **Conflitos:** o médico não tem duas consultas ativas sobrepostas, nem o paciente. Um horário só é livre se cabe inteiro na grade, fora de bloqueio e sem consulta ativa.
- **Paciente:**
  - agendar e remarcar exigem consentimento vigente;
  - cancelar e remarcar só com 24 h ou mais de antecedência;
  - confirmar presença e cancelar não exigem consentimento vigente;
  - motivo da consulta: Primeira consulta ou Retorno;
  - motivo do cancelamento: lista fixa, que não vai em e-mail.
- **Médico desativado:** não aparece para agendar; as consultas dele continuam visíveis para a clínica.
- **Cancelada pela clínica:** o paciente recebe um e-mail avisando (sem o motivo).
- **Lembrete:** e-mail 24 h antes para consultas confirmadas ou aguardando, quando marcadas com mais de 24 h de antecedência. Uma única vez, mesmo com mais de uma instância da API.
- **E-mails:** dia, hora e tipo da consulta e o link para Minhas consultas. Nunca nome do médico, especialidade, motivo, nome da clínica ou dado de saúde.
- **Auditoria:** criação, remarcação, confirmação, cancelamento e desfecho das consultas; alteração da grade e dos bloqueios.
- **Isolamento:** toda leitura e escrita filtrada por `ClinicId`; o lembrete, que roda sem usuário, abre o escopo da clínica de cada consulta.

## API (parte 1)

Equipe (2FA obrigatório para médico e admin):

- `GET /api/doctors/{id}/schedule` e `PUT` (recepção e admin): duração, tipos e intervalos por dia da semana.
- `GET /api/doctors/{id}/blocks`, `POST` e `DELETE /{blockId}` (recepção e admin).
- `GET /api/doctors/{id}/slots?from=&to=&type=`: horários livres (até 62 dias por consulta).
- `GET /api/appointments?from=&to=&doctorId=`: o médico só vê as dele.
- `POST /api/appointments`, `POST /{id}/reschedule`, `POST /{id}/cancel` (recepção e admin).
- `POST /{id}/outcome` (`completed` ou `no_show`): médico nas dele, recepção e admin.

Paciente:

- `GET /api/my/doctors`: médicos ativos que atendem (nome, especialidade, tipos).
- `GET /api/my/doctors/{id}/slots?from=&to=&type=`.
- `GET /api/my/appointments`, `POST`, `POST /{id}/confirm`, `/cancel` e `/reschedule`.

## Telas

- **Parte 1, equipe:**
  - **Agenda:** dia por dia, filtro por médico, nova consulta (paciente, médico, tipo, dia e horário livre, motivo) e popup de detalhes com remarcar, cancelar e marcar realizada ou faltou.
  - **Médicos:** no detalhe do médico, popup "Agenda do médico" com duração, tipos, grade semanal e bloqueios.
- **Parte 2, paciente e Painel:** Início e Minhas consultas (conforme telas-do-paciente.md) e o Painel da equipe com as consultas do dia e a pendência de revogação (decisão 3 de telas-do-paciente.md).

## Critérios de aceite (parte 1)

1. Horários livres respeitam grade, bloqueios, duração e consultas ativas do médico.
2. Não há duas consultas ativas sobrepostas para o mesmo médico nem para o mesmo paciente, também com dois pedidos ao mesmo tempo para o mesmo horário.
3. O paciente sem consentimento vigente não agenda nem remarca; com menos de 24 h não cancela nem remarca; fora de 2 h a 60 dias ou com 3 consultas futuras não agenda. A recepção pode.
4. O médico só lê as próprias consultas e só marca o desfecho delas; não edita grade nem marca consultas.
5. Consultas e horários de uma clínica nunca aparecem para outra.
6. O lembrete sai uma vez, 24 h antes, sem dado de saúde.
