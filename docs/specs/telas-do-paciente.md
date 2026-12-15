# Spec: telas do paciente, termos e recuperação de acesso

Status: decisões aprovadas em 2026-12-13. O front-end ainda não foi implementado.

Protótipo navegável (padrão visual "Equilibrada"): https://claude.ai/artifact/SkqxU1rg6GN8d4mrzjqEnm. Use o botão **Protótipo** para abrir cada tela e trocar o perfil simulado.

## Objetivo

Hoje o paciente entra no mesmo casco da equipe da clínica, onde só "Segurança da conta" funciona. Esta spec define:

- a área do paciente;
- o ciclo de consentimento (aceite, nova versão e revogação);
- a recuperação de senha e a confirmação de e-mail.

O objetivo é que o back-end das Etapas 2 a 4 entregue o que essas telas precisam.

## Decisões

| # | Tema | Decisão |
|---|---|---|
| 1 | Agendamento | O paciente agenda sozinho, em horário livre, e a consulta já nasce **confirmada**. A recepção continua marcando, remarcando e cancelando. Consulta marcada pela clínica nasce **aguardando confirmação** do paciente. |
| 2 | Cancelamento e remarcação | O paciente pode cancelar ou remarcar até **24 h antes** do início. Depois disso, só a recepção. A regra vale no servidor, não só na tela. |
| 3 | Revogação do consentimento | As consultas já marcadas **continuam**. A clínica recebe uma pendência ("revogou o consentimento e tem consultas marcadas") para falar com o paciente. Nada é cancelado automaticamente. |
| 4 | Termos desatualizados | Depois do login, o paciente vê a tela "Atualizamos os termos" e pode **adiar** o aceite. Enquanto não aceitar a versão vigente (ou se revogou), **não pode agendar, remarcar nem entrar em teleconsulta**. Pode ver as consultas, confirmar presença e cancelar. |
| 5 | Sala de espera | Abre **15 min antes** do horário da teleconsulta. |
| 6 | Recuperação de senha | Link válido por **30 min**, de **uso único**. Trocar a senha encerra as outras sessões (security stamp) e **não altera o 2FA**. Quem perdeu o autenticador usa um código de recuperação ou pede ao admin. |
| 7 | Direitos do titular | Pedidos de **cópia** e de **exclusão** viram pendências para o **admin da clínica**, com prazo de **15 dias**. Na exclusão, saem a conta e os dados de contato; o prontuário fica guardado pelo prazo legal, com acesso restrito e auditado. Correção de nome, CPF e nascimento é feita pela recepção. |
| 8 | Paciente em várias clínicas | **Uma conta por clínica**, como hoje (`ClinicId` no usuário). O mesmo e-mail em outra clínica é outro cadastro. |

## Telas

### Navegação do paciente

O casco é o mesmo da equipe, com estas abas:

- **Início**
- **Minhas consultas**
- **Privacidade e termos**

"Segurança da conta" fica no menu da conta. O 2FA é opcional para o paciente. O paciente nunca vê Painel, Agenda nem Pacientes e médicos, e a API recusa essas rotas para o perfil Patient.

### Início

- Destaque da próxima consulta:
  - data, médico, especialidade e tipo;
  - "Aguardando sua confirmação" com o botão **Confirmar presença**, quando a clínica marcou;
  - para teleconsulta: **Entrar na sala de espera** (bloqueado até 15 min antes, ou sem consentimento vigente), com o horário de abertura, e **Testar câmera e microfone**;
  - para consulta presencial: o endereço da clínica.
- Lista das próximas consultas, cartão "Precisa de atendimento?" com **Agendar consulta**, situação dos termos e dicas para a teleconsulta.
- Com consentimento desatualizado ou revogado: aviso no topo, com o link para Privacidade e termos, e os botões de agendar bloqueados.

### Minhas consultas

- **Abas:** Próximas e Anteriores.
- **Popup de detalhes:**
  - mostra quando, tipo, local ou acesso e motivo;
  - ações: **Confirmar presença** (se aguardando), **Cancelar** e **Remarcar** (só com 24 h ou mais de antecedência);
  - com menos de 24 h: "fale com a recepção".
- **Cancelar:** popup com o motivo (lista fixa). O motivo não vai em e-mail.
- **Agendar e remarcar:** popup em 3 etapas:
  1. tipo e médico;
  2. dia e horário livre (o paciente não pode ter duas consultas no mesmo horário);
  3. confirmação e motivo (Primeira consulta ou Retorno).

### Privacidade e termos

- **Cartão do consentimento:** situação (aceito, versão antiga ou revogado), **Ler os termos**, **Revogar** (popup que explica o que muda e pede "Entendi") e **Aceitar a versão vigente**.
- **Histórico:** aceites e revogações, com versão e data.
- **Seus direitos:** pedir cópia, corrigir dados (orienta a falar com a recepção) e pedir exclusão (avisa que o prontuário fica guardado).

### Termos atualizados (após o login)

Tela cheia no layout do Acesso. Mostra:

- a versão aceita e a vigente;
- "O que mudou";
- o texto completo em popup;
- o checkbox de aceite;
- **Aceitar e continuar** e **Agora não**. "Agora não" abre um popup que explica o bloqueio e oferece **Continuar sem aceitar** ou **Sair**.

### Esqueci minha senha

- **Popup no Acesso:** pede o e-mail. A resposta é sempre a mesma, exista a conta ou não, e mostra o e-mail mascarado. O reenvio fica liberado depois de 60 s.
- **Página do link:** nova senha e confirmação, com as regras de senha. Ao concluir: "Senha alterada; sessões encerradas; o 2FA continua valendo".
- **Link expirado ou já usado:** página própria com **Pedir novo link**.

### Confirmação de e-mail

- **Depois do cadastro:** "Confirme seu e-mail", com reenvio liberado depois de 60 s e a opção de corrigir o e-mail.
- **Página do link:** "Confirmando…" e depois "E-mail confirmado" com **Entrar**.
- **Link expirado:** pede o e-mail e responde de forma neutra.

### Lado da equipe

- **Painel:** a pendência "X revogou o consentimento e tem consultas marcadas" abre a ficha do paciente.
- **Ficha do paciente:** mostra "Revogado em" quando for o caso.

## O que a API precisa entregar

O que já existe: registro, login, 2FA, `GET /api/auth/me`, a entidade `Consent` (tipo, versão, `GrantedAt`, `RevokedAt`, IP) e o isolamento por `ClinicId`. Não existem endpoints de consentimento, consultas ou e-mail.

### Etapa 2: consentimento, e-mail e auditoria

- **Versões dos termos por clínica:**
  - número, data de vigência, texto e resumo do que mudou;
  - só o admin publica uma nova versão.
- **Consentimento do paciente:**
  - endpoints para ler a situação, o histórico, aceitar a versão vigente e revogar;
  - aceite e revogação registram data e IP;
  - o cadastro grava o aceite da versão vigente.
- **Bloqueio no servidor:** agendar, remarcar e entrar em teleconsulta exigem consentimento vigente (decisão 4).
- **Pendência de revogação para a clínica:** decisão 3.
- **Envio de e-mail** por uma abstração na Application, com o provedor na Infrastructure:
  - as mensagens nunca levam dados de saúde, motivo da consulta nem CPF;
  - em desenvolvimento, use um provedor de teste (arquivo ou log) que não grave o conteúdo do link no log de produção.
- **Confirmação de e-mail:**
  - `RequireConfirmedEmail` para o paciente;
  - endpoints de confirmar e de reenviar, com resposta neutra e limite de taxa.
- **Recuperação de senha:**
  - token de 30 min e uso único;
  - endpoints de pedir (resposta neutra e limite de taxa) e de redefinir;
  - a troca atualiza o security stamp e não toca no 2FA (decisão 6).
- **Pedidos do titular:** cópia e exclusão, com prazo de 15 dias e responsável no admin (decisão 7).
- **Auditoria:** aceites, revogações, pedidos do titular, trocas de senha e visualização de CPF.

### Etapa 3: cadastros

- O paciente vê só os próprios dados.
- A equipe vê os pacientes da própria clínica, com a situação do consentimento.

Decisões de 2026-12-15 (fichas de pacientes):

- **Acesso de quem a recepção cadastra:** convite pessoal por e-mail. A conta nasce sem senha; o link vale **7 dias**, é de **uso único** e cria a senha, confirma o e-mail e grava o aceite da versão vigente dos termos.
- **Cadastro pelo link da clínica:** passa a pedir **CPF e data de nascimento**; a ficha nasce junto com a conta. Um CPF que já é paciente da clínica é recusado com uma mensagem que não confirma isso a quem não está logado.
- **Correção:** recepção e admin corrigem nome, CPF, nascimento e telefone. A troca do CPF fica na auditoria sem o número; as outras correções registram só os campos alterados. O e-mail só muda enquanto o convite estiver pendente (o convite antigo deixa de valer).
- **Permissões:** recepção e admin cadastram e corrigem; o médico consulta a lista e a ficha. Médico e admin precisam do 2FA ativo.
- **CPF:** a lista e a ficha mostram o CPF mascarado (`•••.456.789-••`). O CPF inteiro só sai pelo "Mostrar", que grava a visualização na auditoria. A busca aceita parte do nome ou o CPF inteiro, sempre no corpo da requisição, nunca na URL.
- **Conta excluída a pedido do titular:** a ficha continua na lista, só para consulta.

### Etapa 4: agenda

- **Consultas:** paciente, médico, dia e hora, tipo, motivo e situação (aguardando confirmação, confirmada, realizada, cancelada).
- **Horários livres** por médico, sem conflito para o médico nem para o paciente.
- **Endpoints do paciente:** minhas consultas (próximas e anteriores), agendar (nasce confirmada), confirmar presença, cancelar com motivo e remarcar. Cancelar e remarcar só com 24 h ou mais de antecedência (decisão 2).
- **Lembrete por e-mail 24 h antes**, sem dados de saúde.
- **Toda consulta filtrada por `ClinicId`:** o paciente só enxerga as próprias.

### Etapa 5: teleconsulta

- A sala de espera libera a entrada 15 min antes (decisão 5) e exige consentimento vigente.

## Critérios de aceite

1. O perfil Patient vê só Início, Minhas consultas, Privacidade e termos e Segurança, e a API recusa as rotas da equipe.
2. O paciente sem consentimento vigente não consegue agendar, remarcar nem entrar em teleconsulta, nem chamando a API direto.
3. Cancelar ou remarcar com menos de 24 h é recusado pela API para o paciente e permitido para a recepção.
4. Revogar não cancela consultas e gera a pendência para a clínica.
5. "Esqueci minha senha", a confirmação e o reenvio respondem igual para e-mails existentes e inexistentes, e têm limite de taxa.
6. O link de senha expira em 30 min, vale uma vez e não altera o 2FA. Depois da troca, as outras sessões caem.
7. Nenhum e-mail, log ou URL carrega dado de saúde, motivo da consulta ou CPF.
8. Aceites, revogações, pedidos do titular e trocas de senha ficam na auditoria.

## Fora de escopo e pendências

- **Texto dos termos:** o texto jurídico dos Termos e da Política de Privacidade é responsabilidade da clínica e precisa de validação jurídica. O protótipo usa um resumo.
- **Prazo legal do prontuário e conformidade:** o prazo de guarda do prontuário e o atendimento formal aos direitos do titular dependem de orientação jurídica. O software registra e encaminha os pedidos, mas não garante conformidade com a LGPD por si só.
- **Etapas futuras:** a sala de vídeo (Etapa 5), as receitas e os atestados (Etapa 7) entram depois; as telas já reservam o lugar.
- **Contato do paciente:** alterar telefone e e-mail pelo próprio paciente fica para uma próxima versão.
