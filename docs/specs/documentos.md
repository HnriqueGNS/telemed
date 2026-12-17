# Receitas, atestados e pedidos de exames (Etapa 7)

O médico emite documentos para o paciente, assinados digitalmente com certificado ICP-Brasil em nuvem. Esta spec reúne as decisões tomadas com o responsável pelo produto e o comportamento que o sistema implementa. Ela não define regras clínicas nem substitui a orientação jurídica sobre documentos médicos eletrônicos (Resolução CFM 2.299/2021 e normas da ICP-Brasil).

## Decisões

| # | Tema | Decisão |
|---|---|---|
| 1 | Documentos | **Receita, atestado e pedido de exames.** Receita simples (medicamentos sem controle especial), atestado e pedido de exames. A receita de controle especial (Portaria SVS/MS 344/1998) fica fora desta etapa. |
| 2 | Assinatura | **Certificado ICP-Brasil em nuvem.** O médico assina com o próprio certificado em nuvem, num prestador de serviço de confiança (PSC) credenciado pelo ITI, como VIDaaS, BirdID ou SafeID. O Telemed gera o PDF, o PSC assina, e o PDF volta assinado (PAdES). O Telemed nunca guarda a chave nem a senha do médico. |
| 3 | Entrega | **Na conta, com QR.** O PDF assinado fica na conta do paciente para baixar. O e-mail só avisa que há um documento novo, sem dizer qual nem trazer dado de saúde. O PDF traz um QR e um código para a farmácia ou o empregador conferirem a autenticidade. |
| 4 | Medicamentos | **Itens em texto.** Cada item da receita tem medicamento e concentração, posologia e quantidade, digitados pelo médico. Sem base oficial de medicamentos por enquanto. |

## Regras

- **Quem emite:** só o médico da consulta, com a consulta ativa ou realizada (não cancelada nem com falta), a partir de 15 minutos antes do início. É a mesma janela da evolução do prontuário.
- **Fluxo:**
  1. O médico preenche o documento e escolhe "Assinar e emitir". O documento é criado como **aguardando assinatura**, que só o autor vê.
  2. O médico vai para a página do PSC e autoriza a assinatura (OAuth 2.0 com PKCE, padrão do ITI para PSCs).
  3. Na volta, o Telemed gera o PDF, assina pelo PSC e o documento fica **assinado**.
  4. Se o médico desistir ou a autorização falhar, o documento continua aguardando assinatura e pode ser assinado de novo ou descartado.
- **Documento assinado** não muda nem é apagado. Se houver erro, o médico **cancela** o documento, com um motivo, e emite outro. A verificação pública passa a mostrar "Cancelado".
- **Conteúdo:**
  - **Receita:** de 1 a 20 itens. Cada item tem medicamento e concentração (até 200 caracteres), posologia (até 500) e quantidade (até 100). Orientações gerais são opcionais (até 2.000).
  - **Atestado:**
    - de **afastamento**: número de dias, de 1 a 365, a partir de uma data, que pode ser a da consulta ou até 30 dias antes dela;
    - de **comparecimento**: data e horário da consulta.
    - O CID-10 é opcional e só entra no atestado se o médico marcar que o paciente autorizou (Resolução CFM 1.658/2002, art. 5º). Observações são opcionais.
  - **Pedido de exames:** de 1 a 30 exames, cada um com até 200 caracteres. A indicação clínica é opcional (até 2.000).
- **PDF:**
  - nome e CNPJ da clínica;
  - título do documento;
  - nome do paciente e o conteúdo;
  - cidade/data da emissão;
  - nome do médico, CRM/UF;
  - a frase "Documento assinado digitalmente (ICP-Brasil)";
  - código de verificação e QR para a página de verificação;
  - orientação para conferir a assinatura em `validar.iti.gov.br`.
  - Não traz CPF nem endereço do paciente: a receita simples não exige e o atestado identifica o paciente pelo nome. Ver pendências.
- **Assinatura:** PAdES, com o hash (SHA-256) calculado pelo Telemed e assinado pelo PSC. O Telemed monta o CMS com o certificado devolvido pelo PSC.
- **Criptografia e privacidade:**
  - O conteúdo do documento e o PDF assinado são gravados com a criptografia de campos existente.
  - Nada clínico vai para logs, URLs, e-mails ou para os dados da auditoria.
  - O código de verificação não contém dado pessoal.
- **Verificação pública** (`/validar/{código}`, sem login):
  - mostra só o tipo, a data da assinatura, o médico e CRM/UF, a clínica, a situação (válido ou cancelado) e o SHA-256 do PDF assinado, para conferir que o arquivo é o mesmo;
  - não mostra o paciente nem o conteúdo;
  - o código tem 80 bits aleatórios e a rota tem limite de requisições por IP.
- **Paciente:** vê e baixa os próprios documentos assinados, inclusive os cancelados, que aparecem marcados. Os que aguardam assinatura não aparecem.
- **Acesso clínico:**
  - Médicos com vínculo ao paciente (regra do prontuário) veem os documentos assinados no prontuário e baixam o PDF.
  - Recepção e admin não veem documentos.
  - Sem vínculo, a API responde 404.
- **Isolamento:** a tabela tem `ClinicId` e o filtro global de clínica. A verificação pública ignora o filtro só para achar o código e devolve apenas os dados listados acima.
- **Exclusão a pedido do titular:** os documentos ficam guardados, como o prontuário.

## Configuração da assinatura

`Signature:Provider`:

- **`Psc`:** PSC com a API padrão do ITI. Configura-se:
  - `Signature:Psc:BaseUrl`, `ClientId` e `ClientSecret`, este como segredo, por variável de ambiente;
  - `Signature:Psc:RedirectUri`, a URL pública de `/api/documents/signature/callback`, cadastrada no PSC.
- **`Dev`:** só em Development e nos testes. Assina com um certificado autoassinado gerado na subida. Simula a ida e a volta do PSC, com PKCE, para testar o fluxo sem contrato. O PDF diz que a assinatura é de teste, sem valor legal.

Comportamento por ambiente:

- Sem `Provider` em Development e nos testes, vale o `Dev`.
- Sem `Provider` fora deles, a API sobe, mas a emissão fica indisponível: responde 503 com uma mensagem clara. Assim, a implantação atual continua funcionando até haver contrato com um PSC.
- Com `Psc` incompleto, a API não sobe. No conjunto de produção, as variáveis ficam em `deploy/env.example`.

## Auditoria

| Ação | Quando | Dados |
|---|---|---|
| `document.created` | Documento criado (aguardando assinatura) | tipo |
| `document.signed` | Assinatura concluída | tipo |
| `document.signature_failed` | PSC recusou ou falhou | tipo |
| `document.discarded` | Rascunho descartado | tipo |
| `document.cancelled` | Documento assinado cancelado | tipo |
| `document.downloaded` | PDF baixado (médico ou paciente) | tipo |

## API

| Rota | Quem | O quê |
|---|---|---|
| `GET /api/appointments/{id}/documents` | Médico da consulta | Documentos da consulta, incluindo os que aguardam assinatura |
| `POST /api/appointments/{id}/documents` | Médico da consulta | Cria o documento e devolve a URL do PSC |
| `POST /api/documents/{id}/sign` | Autor | Nova tentativa: devolve outra URL do PSC |
| `DELETE /api/documents/{id}` | Autor | Descarta o que aguarda assinatura |
| `POST /api/documents/{id}/cancel` | Autor | Cancela um assinado, com motivo |
| `GET /api/documents/signature/callback` | Autor (volta do PSC) | Assina e redireciona ao front |
| `GET /api/patients/{id}/documents` | Médico com vínculo | Documentos assinados do paciente |
| `GET /api/documents/{id}/pdf` | Médico com vínculo ou o paciente | PDF assinado |
| `GET /api/me/documents` | Paciente | Os próprios documentos assinados |
| `GET /api/public/documents/{código}` | Qualquer pessoa | Verificação |

As rotas de médico exigem 2FA (`ClinicalAccess`).

## Telas

- **Prontuário, na consulta:** cartão "Documentos da consulta", com:
  - "Receita", "Atestado" e "Pedido de exames", cada um com o formulário em popup;
  - a lista dos documentos com a situação;
  - para os que aguardam assinatura, "Assinar" e "Descartar";
  - para os assinados, "Baixar PDF" e "Cancelar".
- **Prontuário, geral:** cartão "Documentos emitidos", com os documentos assinados do paciente.
- **Paciente:** "Meus documentos", com a lista e o download.
- **Verificação pública:** `/validar/{código}` e campo para digitar o código.

## Critérios de aceite

1. O médico emite os três tipos de documento, assina pelo PSC e o PDF assinado fica disponível para ele e para o paciente.
2. O PDF tem assinatura PAdES com o certificado do médico, além do código e do QR de verificação.
3. A verificação pública mostra a situação e o SHA-256 do PDF, sem o paciente nem o conteúdo, e passa a mostrar "Cancelado" depois do cancelamento.
4. Recepção, admin, médico sem vínculo e outra clínica não acessam os documentos.
5. Conteúdo e PDF estão cifrados no banco; logs, e-mails e auditoria não têm conteúdo clínico.

## Pendências

- **Contrato com um PSC** (VIDaaS, BirdID, SafeID ou outro) e cadastro da URL de retorno. Até lá, só a assinatura de desenvolvimento funciona. A integração segue a API padrão do ITI para PSCs e precisa ser homologada com o PSC escolhido, inclusive a validação do PDF em `validar.iti.gov.br`.
- **Inscrição da plataforma no CRM** e diretor técnico médico, exigidos pela Resolução CFM 2.299/2021: obrigação de quem opera o sistema.
- **Receita de controle especial** e receita antimicrobiana (retenção da 2ª via): fora desta etapa.
- **CPF ou outro identificador do paciente no atestado:** definir com orientação jurídica. Hoje vai só o nome.
- **Assinatura das evoluções do prontuário:** fica pendente. Assinar cada evolução pelo PSC exige uma autorização por evolução ou uma sessão de assinatura, a definir.
- **Download do PDF pela farmácia a partir do código:** hoje a verificação mostra só os metadados e o hash.
