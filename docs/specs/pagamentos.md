# Pagamentos das consultas (Etapa 8, parte 1)

A clínica cobra as consultas pelo Telemed. O paciente paga online pelo Mercado Pago, e a recepção também registra pagamentos feitos no balcão. Esta spec reúne as decisões tomadas com o responsável pelo produto e o comportamento que o sistema implementa. Ela não define obrigações fiscais (nota fiscal, recibo de saúde para o IR), que ficam com a clínica.

A parte 2 da Etapa 8 (painel administrativo: indicadores e financeiro, equipe e perfis, consulta da auditoria e configurações da clínica num só lugar) tem spec própria.

## Decisões

| # | Tema | Decisão |
|---|---|---|
| 1 | Cobrança | **Online e baixa manual.** O paciente paga por um link do gateway (Pix, cartão ou boleto), na página do próprio gateway: o Telemed nunca recebe dado de cartão. O gateway avisa a confirmação ao Telemed. A recepção também registra pagamentos em dinheiro, maquininha, Pix direto ou outra forma. |
| 2 | Momento | **A clínica escolhe.** Uma configuração da clínica diz se a teleconsulta exige pagamento antes. A presencial pode sempre ser paga no local. |
| 3 | Preço | **Por médico e tipo.** Cada médico tem um valor para teleconsulta e outro para presencial. O valor vai para a consulta na hora de agendar. A equipe pode dar desconto ou isentar, com motivo. |
| 4 | Gateway | **Mercado Pago (Checkout Pro).** Outros gateways ficam possíveis depois. No desenvolvimento há um gateway de teste. |
| 5 | Sem pagamento antes | **A sala não abre.** A consulta continua marcada, com o aviso "aguardando pagamento". O paciente pode pagar até a hora, mas só entra na sala depois de pago, isento ou com baixa manual. Nada é cancelado sozinho. |
| 6 | Estorno | **Automático.** Consulta paga online e depois cancelada, pela clínica ou pelo paciente (no prazo que a agenda já permite), é devolvida sozinha pelo gateway. |
| 7 | Conta | **A conta de cada clínica.** O admin cola as credenciais da conta Mercado Pago da clínica nas configurações. Elas ficam criptografadas e nunca voltam para a tela, e cada clínica recebe direto. |

## Regras

### Preço e cobrança

- O médico tem dois valores opcionais: teleconsulta e presencial, em reais com centavos, de R$ 1,00 a R$ 100.000,00. **Só o admin altera.** Sem valor, a consulta daquele tipo não é cobrada pelo Telemed.
- Ao agendar (pela equipe ou pelo paciente), se o médico tem valor para o tipo da consulta, nasce uma **cobrança** com esse valor. Mudar o valor do médico depois não muda as cobranças existentes.
- Remarcar a consulta mantém a cobrança, inclusive se já foi paga.
- Uma consulta tem no máximo uma cobrança.

### Situações da cobrança

| Situação | Quando |
|---|---|
| `pending` (a pagar) | Nasce assim. |
| `paid` (paga) | O gateway confirmou ou a equipe deu baixa manual. |
| `waived` (isenta) | A equipe isentou, com motivo. |
| `cancelled` (cancelada) | A consulta foi cancelada antes de qualquer pagamento. |
| `refund_pending` (a devolver) | A consulta paga foi cancelada e a devolução ainda não terminou. |
| `refunded` (devolvida) | O gateway confirmou a devolução ou a equipe registrou a devolução feita no balcão. |

### Pagamento online

1. O paciente, em "Minhas consultas", escolhe **Pagar**. O Telemed cria um checkout no Mercado Pago da clínica e o leva para lá.
2. O item do checkout diz só "Consulta" e o nome da clínica. **Não vai** especialidade, médico, motivo nem dado do paciente, porque revelariam dado de saúde. A referência externa é o id da cobrança.
3. O Mercado Pago avisa o Telemed (webhook com assinatura). O Telemed confere a assinatura e **busca o pagamento na API do Mercado Pago**, que é a fonte da verdade: não confia no corpo do aviso nem no retorno do navegador.
4. Só marca como paga se o pagamento estiver aprovado, a referência for a cobrança e o valor e a moeda (BRL) baterem. Pagamento aprovado com valor diferente (por exemplo, desconto dado depois de o paciente abrir o checkout) ou em dobro é estornado no Mercado Pago, e a cobrança continua como estava.
5. Na volta do checkout, a tela consulta o Mercado Pago pela referência, para não depender só do aviso.
6. Só cobranças `pending` podem ser pagas online. Como a cobrança da consulta cancelada deixa de estar a pagar, isso vale para consultas marcadas e também para as já realizadas, quando a clínica aceita pagamento depois.

### Baixa manual e ajustes (recepção e admin)

- **Registrar pagamento:** forma (dinheiro, cartão na maquininha, Pix direto, outra) para uma cobrança `pending`.
- **Desconto:** novo valor menor que o atual e de pelo menos R$ 1,00, com motivo, enquanto `pending`.
- **Isentar:** com motivo, enquanto `pending`.
- **Registrar devolução:** para uma cobrança `refund_pending` paga no balcão.
- **Tentar a devolução de novo:** para uma cobrança `refund_pending` paga online cujo estorno falhou.
- Motivos: até 300 caracteres, gravados com a criptografia de campos.

### Cancelamento e estorno

- Consulta cancelada com a cobrança `pending` → `cancelled`.
- Consulta cancelada com a cobrança paga **online** → `refund_pending` e o Telemed pede o estorno total ao Mercado Pago na hora. Se der certo → `refunded`. Se falhar, a cobrança fica `refund_pending`, com a falha registrada, e aparece para a equipe tentar de novo.
- Consulta cancelada com a cobrança paga **no balcão** → `refund_pending`, para a equipe devolver e registrar.
- Falta (no_show) e consulta realizada não mudam a cobrança.
- Um estorno feito direto no painel do Mercado Pago chega pelo webhook e marca `refunded`.

### Teleconsulta com pagamento antes

- Configuração da clínica: **teleconsulta exige pagamento antes** (padrão: não).
- Com ela ligada, o paciente com cobrança `pending` não entra na sala de espera: a API responde que falta o pagamento, e a tela oferece **Pagar**. Paga, isenta ou sem cobrança, entra normalmente.
- O médico vê na consulta que o pagamento está pendente.
- A regra vale no momento da entrada: ligar ou desligar a configuração vale para as consultas já marcadas.

### Credenciais do Mercado Pago da clínica

- O admin informa o **access token** e a **chave secreta do webhook** da conta da clínica. Ao salvar, o Telemed testa o token no Mercado Pago.
- Ficam gravados com a criptografia de campos e **nunca voltam** na API: a tela mostra só se está configurado.
- O admin pode trocar ou remover as credenciais. Sem credenciais, a clínica recebe só no balcão: o botão **Pagar** não aparece, e a teleconsulta que exige pagamento antes depende da baixa manual.
- A URL do webhook é por clínica: `https://<domínio>/api/payments/webhooks/mercadopago/<id da clínica>`. A tela mostra essa URL para o admin cadastrar no Mercado Pago.

### Acesso e isolamento

- **Paciente:** vê o valor e a situação da cobrança das próprias consultas e paga.
- **Recepção e admin:** veem as cobranças e fazem a baixa manual, os descontos, as isenções e as devoluções.
- **Médico:** vê só a situação (paga, a pagar, isenta) das próprias consultas, sem ações.
- A tabela de cobranças tem `ClinicId` e o filtro global de clínica. O webhook é anônimo: acha a clínica pela URL, confere a assinatura com a chave dela e só então abre o escopo daquela clínica.

### Privacidade

- Nenhum dado de saúde vai para o Mercado Pago (ver o item do checkout acima).
- Logs registram só ids e situações, nunca credenciais, valores de motivo ou o corpo do aviso.
- A cópia de dados do titular inclui as cobranças (valor, situação, datas).
- Exclusão a pedido do titular: as cobranças ficam guardadas, por obrigação fiscal da clínica, e não trazem nome nem documento do paciente.

## Configuração

`Payments:Provider`:

| Valor | Uso |
|---|---|
| `Dev` | Gateway de teste: o checkout é uma página do próprio Telemed que aprova na hora. Só aceito em Development e Testing, onde é o padrão. |
| `MercadoPago` | Usa as credenciais de cada clínica. `Payments:MercadoPago:BaseUrl` muda o endereço da API (padrão `https://api.mercadopago.com`). |
| vazio | Fora do desenvolvimento: pagamento online indisponível; a baixa manual funciona. |

A URL pública (`Email:LinkBaseUrl`) monta as URLs de volta do checkout e do webhook.

## Auditoria

| Ação | Quando | Dados |
|---|---|---|
| `payment.paid` | Pago online ou baixa manual | `online` ou a forma |
| `payment.discounted` | Desconto | — |
| `payment.waived` | Isenção | — |
| `payment.refund_requested` | Estorno pedido ao gateway | — |
| `payment.refund_failed` | O gateway recusou ou falhou | — |
| `payment.refunded` | Devolução confirmada ou registrada | `online` ou `manual` |
| `clinic.payment_settings` | Mudou a regra de pagamento ou as credenciais | os campos alterados, nunca os valores |
| `doctor.prices` | Mudou os valores de um médico | — |

## API

| Método e rota | Quem | O quê |
|---|---|---|
| `GET /api/appointments/{id}/payment` | Equipe (o médico só as dele) | Cobrança da consulta (204 sem cobrança) |
| `POST /api/payments/{id}/manual` | Recepção, admin | Baixa manual `{ method }` |
| `POST /api/payments/{id}/discount` | Recepção, admin | `{ amountCents, reason }` |
| `POST /api/payments/{id}/waive` | Recepção, admin | `{ reason }` |
| `POST /api/payments/{id}/refund` | Recepção, admin | Registra a devolução no balcão ou tenta o estorno online de novo |
| `GET /api/my/appointments/{id}/payment` | Paciente | Cobrança da própria consulta, consultando o gateway se estiver a pagar |
| `POST /api/my/appointments/{id}/payment/checkout` | Paciente | `{ checkoutUrl }` |
| `POST /api/payments/webhooks/mercadopago/{clinicId}` | Anônimo, com assinatura | Aviso do Mercado Pago |
| `GET /api/payments/dev-checkout` | Só com o gateway de teste | Aprova e volta |
| `PUT /api/doctors/{id}/prices` | Admin | `{ telehealthCents, inPersonCents }` |
| `GET /api/clinic/payment-settings` | Admin | Regra, se tem credenciais e a URL do webhook |
| `PUT /api/clinic/payment-settings` | Admin | Regra e, opcionalmente, novas credenciais ou remoção |

Respostas de consulta (`/api/appointments`, `/api/my/appointments`) trazem um resumo `payment` (`status`, `amountCents`) quando há cobrança.

## Telas

- **Agenda, popup da consulta (equipe):** valor e situação; ações de baixa manual, desconto, isenção e devolução em popups.
- **Médicos (admin):** valores de teleconsulta e presencial na ficha do médico.
- **Dados da clínica (admin):** "Pagamentos": exigir pagamento antes da teleconsulta, credenciais do Mercado Pago e URL do webhook.
- **Minhas consultas (paciente):** valor, situação e o botão **Pagar**; aviso na volta do checkout.
- **Sala de espera:** se falta o pagamento, explica e oferece **Pagar**.

## Critérios de aceite

1. Agendar com médico que tem valor cria a cobrança; sem valor, não cria.
2. O paciente paga pelo checkout e a cobrança só fica paga depois de o Telemed confirmar no gateway (aviso com assinatura válida ou consulta na volta).
3. Aviso com assinatura inválida, de outra clínica, com valor diferente ou não aprovado não marca nada.
4. Com a regra ligada, a sala de espera não abre para cobrança a pagar e abre depois de paga ou isenta.
5. Cancelar consulta paga online pede o estorno e marca devolvida; se o estorno falhar, fica a devolver e a equipe tenta de novo.
6. Credenciais nunca aparecem em respostas, logs ou auditoria; uma clínica não vê nem altera cobranças de outra.

## Pendências

- Homologação com uma conta real do Mercado Pago (o cliente segue a API pública, testado contra um gateway simulado).
- Recibo ou nota fiscal: fora do Telemed por enquanto.
- Cobrança de falta e multa por cancelamento em cima da hora: não definidas.
- Conexão das contas pelo OAuth do Mercado Pago (no lugar de colar o token) e outros gateways.
