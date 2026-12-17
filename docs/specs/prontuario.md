# Prontuário eletrônico (Etapa 6)

Registro clínico do paciente, criptografado e auditado. Esta spec reúne as decisões tomadas com o responsável pelo produto e o comportamento que o sistema implementa. Ela não define regras clínicas nem substitui a orientação jurídica sobre guarda e conteúdo do prontuário (CFM e Lei 13.787/2018).

## Decisões

| # | Tema | Decisão |
|---|---|---|
| 1 | Registro | **SOAP + resumo.** Cada consulta tem uma evolução nos campos Subjetivo, Objetivo, Avaliação e Plano, com CID-10 opcional. O paciente tem um resumo fixo: alergias, medicamentos em uso, problemas e antecedentes. |
| 2 | Acesso | **Médicos com vínculo.** Lê o prontuário de um paciente o médico que já o atendeu (consulta realizada) ou que tem consulta ativa com ele (aguardando confirmação ou confirmada). Recepção e admin não leem nada clínico. Cada leitura fica na auditoria. |
| 3 | Alteração | **Rascunho, finalização e adendo.** O médico salva a evolução como rascunho e depois a finaliza. Finalizada, ela não muda nem é apagada: correções viram adendos, com data e autor. Rascunhos só o autor vê. |
| 4 | Paciente | **Só na cópia dos dados.** O prontuário entra na cópia que o paciente pede pela conta (pedido do titular). Rascunhos ficam fora. Não há tela de prontuário para o paciente nesta etapa. |

## Regras

- **Criptografia:** todo texto clínico (campos SOAP, CID-10, adendos e resumo) é gravado com a criptografia de campos existente (AES-GCM, `IFieldEncryptor`). Nada clínico vai para logs, URLs, e-mails ou para os dados da auditoria.
- **Isolamento:** as tabelas do prontuário têm `ClinicId` e o filtro global de clínica; o vínculo é sempre conferido no servidor.
- **Quem escreve a evolução:** só o médico da consulta, com a consulta ativa ou realizada (não cancelada nem com falta), a partir de 15 minutos antes do início (a sala da teleconsulta abre nesse horário). Uma evolução por consulta.
- **Finalizar:** exige ao menos um campo SOAP preenchido. Depois de finalizada, a evolução não aceita mais alterações.
- **Adendo:** só em evolução finalizada, por qualquer médico com vínculo, com texto obrigatório. Não é editado nem apagado.
- **Resumo do paciente:** qualquer médico com vínculo atualiza. Cada gravação cria uma versão nova (a anterior fica guardada); a tela mostra a mais recente, com autor e data.
- **Limites:** cada campo de texto até 10.000 caracteres; CID-10 no formato `A00`, `A00.0` ou `A00.00` (letra, dois dígitos e sufixo opcional), guardado em maiúsculas.
- **Sem vínculo:** a API responde 404, sem revelar se o paciente existe.
- **Exclusão a pedido do titular:** a anonimização da conta não apaga o prontuário, que fica guardado pelo prazo legal, com acesso restrito e auditado.

## Auditoria

| Ação | Quando | Dados |
|---|---|---|
| `record.viewed` | Leitura do prontuário de um paciente | — |
| `record.summary_updated` | Nova versão do resumo | — |
| `record.note_saved` | Rascunho criado ou alterado | — |
| `record.note_finalized` | Evolução finalizada | — |
| `record.addendum_added` | Adendo incluído | — |

## API

Todas as rotas exigem perfil Médico com 2FA (`ClinicalAccess`).

| Rota | O quê |
|---|---|
| `GET /api/patients/{id}/record` | Paciente (nome e nascimento), resumo atual e evoluções (finalizadas e os rascunhos do próprio médico), com adendos; audita `record.viewed` |
| `PUT /api/patients/{id}/record/summary` | Nova versão do resumo |
| `GET /api/appointments/{id}/note` | Evolução da consulta para o médico dela (204 se ainda não existe) |
| `PUT /api/appointments/{id}/note` | Cria ou altera o rascunho |
| `POST /api/appointments/{id}/note/finalize` | Finaliza |
| `POST /api/clinical-notes/{id}/addenda` | Inclui adendo |

## Telas

- **Prontuário** (`/prontuario/{pacienteId}`), para o médico:
  - cabeçalho com nome e idade;
  - resumo (alergias em destaque), editado em popup;
  - linha do tempo das evoluções, da mais recente para a mais antiga, com autor, data, CID-10 e adendos; rascunhos do próprio médico marcados;
  - "Adicionar adendo" abre um popup.
- **Evolução da consulta:** editor SOAP com Salvar rascunho e Finalizar (confirmação em popup), aberto:
  - pelos detalhes da consulta na Agenda ("Evolução");
  - na sala da teleconsulta, abaixo do vídeo;
  - no prontuário, para a consulta escolhida.
- **Acessos:** "Prontuário" nos detalhes da consulta na Agenda e na sala da teleconsulta.

## Critérios de aceite

1. Um médico sem vínculo com o paciente recebe 404 no prontuário; recepção e admin recebem 403.
2. Rascunho só aparece para o autor; evolução finalizada não aceita alteração (409) e recebe adendos.
3. No banco, os textos clínicos ficam cifrados.
4. Cada leitura e cada escrita gera um registro de auditoria sem conteúdo clínico.
5. A cópia dos dados do paciente traz o resumo atual e as evoluções finalizadas com adendos, sem rascunhos.

## Pendências

- Assinatura digital das evoluções (ICP-Brasil) fica para a Etapa 7, junto com receitas e atestados.
- Prazo de guarda e descarte do prontuário dependem de orientação jurídica.
- Busca de pacientes pelo médico: nesta etapa, o acesso é pela consulta (Agenda, Painel e teleconsulta).
