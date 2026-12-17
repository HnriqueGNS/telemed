# Spec: teleconsulta por vídeo (Etapa 5)

Status: decisões aprovadas em 2026-12-16. Em desenvolvimento.

Base: `docs/specs/telas-do-paciente.md` (decisões 4 e 5) e `docs/specs/agenda.md`.

## Decisões

| # | Tema | Decisão |
|---|---|---|
| 1 | Tecnologia | **LiveKit próprio** (open source, Apache 2.0), em contêiner na mesma implantação. Áudio e vídeo não passam por terceiros. A API emite tokens curtos por consulta. |
| 2 | Gravação | **Não grava.** Nada de áudio ou vídeo é guardado; o registro clínico fica no prontuário (Etapa 6). |
| 3 | Admissão | O paciente espera na **sala de espera**, que abre **15 min antes**. O médico vê quem está esperando e clica em **Iniciar**; só então os dois entram na chamada. |
| 4 | Encerramento | A sala aceita entrada até **30 min depois do fim previsto**. O médico clica em **Encerrar** e registra **Realizada** ou, se o paciente não apareceu, **Faltou**. |

## Regras

- Só consultas do tipo **teleconsulta** e ativas (aguardando confirmação ou confirmada). Entrar na sala de espera confirma a presença de quem ainda não tinha confirmado.
- **Paciente:** só as próprias consultas, com **consentimento vigente** (decisão 4 de telas-do-paciente). A recusa vale na API.
- **Médico:** só o médico da consulta, com 2FA (policy `ClinicalAccess`). Recepção e admin não entram na sala.
- **Janela:** de 15 min antes do início até 30 min depois do fim previsto. Fora dela a API recusa com o horário de abertura.
- **Sala:** o nome é o id da consulta (sem dado pessoal). O servidor de vídeo não cria salas sozinho (`auto_create: false`): a API cria a sala ao **Iniciar**, com no máximo 2 participantes, e a apaga ao **Encerrar**. Depois disso nenhum token antigo entra.
- **Tokens:** válidos por 15 min para entrar (o LiveKit renova a sessão já conectada); identidade = id do usuário; nome exibido = nome da pessoa.
- **Presença na espera:** a tela do paciente avisa a API a cada 5 s; o médico vê "aguardando" enquanto o último aviso tiver menos de 20 s.
- **Encerrar:** Realizada exige que a chamada tenha sido iniciada; Faltou só a partir do horário de início. Encerrar grava o desfecho da consulta (o mesmo da agenda) e fecha a sala.
- **Auditoria:** início da chamada, entrada do paciente (token emitido) e encerramento, sem dado de saúde.
- **Sem configuração** do servidor de vídeo, as rotas respondem 503 "teleconsulta indisponível".

## API

Médico (só o da consulta):

- `GET /api/appointments/{id}/room`: situação (`not_open`, `waiting`, `in_call`, `ended`), se o paciente está na espera, horários de abertura e fechamento.
- `POST /api/appointments/{id}/room/start`: cria a sala (se ainda não existir), marca o início e devolve o token do médico. Chamar de novo durante a chamada devolve um token novo (voltar à sala).
- `POST /api/appointments/{id}/room/end` `{ status: completed | no_show }`.

Paciente:

- `POST /api/my/appointments/{id}/room`: entra (ou continua) na sala de espera. Devolve a situação e, quando o médico já iniciou, o token.

## Implantação

- Contêiner `livekit` com `deploy/livekit.yaml`. O Caddy encaminha `/rtc` do próprio domínio para o LiveKit (sinalização por WebSocket), então a CSP do front não muda.
- Mídia por **UDP 7882** e **TCP 7881** abertos no servidor (o LiveKit descobre o IP público). Redes que bloqueiam UDP e essas portas precisam de TURN sobre TLS na 443, que fica como pendência.
- A API fala com o LiveKit pela rede interna (`LiveKit__ApiUrl`), com a chave e o segredo do `.env`.

## Telas

- **Paciente, Início e detalhes:** **Entrar na sala de espera** (habilitado 15 min antes e com consentimento vigente; senão mostra o horário de abertura) e **Testar câmera e microfone** (popup com a prévia da câmera e o nível do microfone).
- **Sala do paciente (`/teleconsulta/{id}`):** prévia da câmera, escolha de câmera e microfone, "Aguardando o médico iniciar"; quando o médico inicia, entra na chamada. Na chamada: vídeo do médico grande, o próprio pequeno, botões de microfone, câmera e sair. Encerrada pelo médico: "Consulta encerrada".
- **Sala do médico (mesma rota):** paciente na espera ou não, **Iniciar consulta**; na chamada, os mesmos controles e **Encerrar** (popup com Realizada ou Faltou). Acesso pela Agenda (detalhes da consulta) e pelo Painel.

## Critérios de aceite

1. O paciente só entra na sala de espera da própria teleconsulta, dentro da janela e com consentimento vigente, nem chamando a API direto.
2. Só o médico da consulta inicia e encerra; recepção, admin e outros médicos recebem 404.
3. O paciente só recebe token depois que o médico inicia; depois de encerrar, a sala deixa de existir.
4. Encerrar registra realizada ou faltou na consulta.
5. Nada é gravado; logs e auditoria sem dado de saúde.
