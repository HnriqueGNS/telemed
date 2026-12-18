# Telemed

Plataforma de telemedicina em desenvolvimento, construída com foco em privacidade e proteção de dados de saúde conforme a **LGPD** (Lei nº 13.709/2018).

## Objetivo

Oferecer uma base sólida para clínicas e profissionais de saúde com:

- Agendamento de consultas
- Teleconsultas por vídeo
- Prontuário eletrônico
- Gestão de pacientes e médicos
- Emissão de receitas e atestados digitais (assinatura ICP-Brasil)
- Consentimento do titular, auditoria de acessos e controle de permissões

## Stack

| Camada | Tecnologia |
|---|---|
| Backend | ASP.NET Core (.NET 10), Entity Framework Core |
| Banco de dados | PostgreSQL 16 |
| Autenticação | ASP.NET Core Identity (cookie HttpOnly, 2FA por TOTP planejado) |
| Front-end | React + TypeScript + Vite, no repositório [telemed-web](https://github.com/HnriqueGNS/telemed-web) |
| Infraestrutura local | Docker Compose |
| Logs | Serilog |

## Arquitetura

Monólito modular com Clean Architecture e suporte a múltiplas clínicas (`ClinicId` com filtro global de isolamento).

```
src/
  telemed.Api/             Controllers, middleware, autenticação
  telemed.Application/     Casos de uso e abstrações
  telemed.Domain/          Entidades e regras de domínio
  telemed.Infrastructure/  EF Core, Identity, integrações
```

O front-end fica em um repositório separado: [telemed-web](https://github.com/HnriqueGNS/telemed-web).

## Como rodar localmente

**Pré-requisitos:** .NET SDK 10, Docker Desktop e Git.

```powershell
# 1. Subir o PostgreSQL e o servidor de vídeo da teleconsulta (LiveKit)
docker compose up -d

# 2. Aplicar as migrations
dotnet tool install --global dotnet-ef
dotnet ef database update --project src/telemed.Infrastructure --startup-project src/telemed.Api

# 3. Rodar a API
dotnet run --project src/telemed.Api
```

A API sobe em `http://localhost:5142`. Verifique em `/health`.

Para o front-end, clone o [telemed-web](https://github.com/HnriqueGNS/telemed-web) (precisa de Node 20+) e, com a API rodando:

```powershell
npm install
npm run dev
```

O front sobe em `http://localhost:5173`, a origem liberada no CORS em desenvolvimento, e encaminha `/api` para a porta 5142.

### Testes

```powershell
dotnet test telemed.slnx
```

Os testes usam SQLite em memória e não precisam do Docker. Os de `tests/telemed.Api.Tests` sobem a API inteira (`WebApplicationFactory`), com o mesmo pipeline de produção: HTTPS, HSTS, cookie `Secure`, CORS, proxy e limite de requisições. O CI (`.github/workflows/ci.yml`) roda build, testes, checagem de pacotes vulneráveis e de migrations pendentes, e constrói a imagem Docker.

### API em container (opcional)

```powershell
docker compose --profile api up -d --build
```

Sobe a API na porta 5142, no lugar do `dotnet run`, e aplica as migrations ao subir. Precisa de `ENCRYPTION_KEY` e `ENCRYPTION_HMAC_KEY` no `.env` (veja o `.env.example`). Se usar o mesmo banco da API local, use as mesmas chaves: com outras, os dados já criptografados ficam ilegíveis.

### Configuração

| Chave | Para quê |
|---|---|
| `ConnectionStrings:Default` | Conexão com o PostgreSQL |
| `Encryption:Key` e `Encryption:HmacKey` | Chaves AES-GCM e HMAC (32 bytes em Base64) dos campos sensíveis e das chaves de sessão |
| `Cors:AllowedOrigins` | Origens do front liberadas para chamadas com cookie; vazio recusa outras origens |
| `ForwardedHeaders:KnownProxies` e `KnownNetworks` | Proxies confiáveis cujo `X-Forwarded-For` é aceito; sem eles, vale o IP da conexão |
| `RateLimiting:Auth:PermitLimit` e `WindowSeconds` | Limite por IP nas ações que recebem senha ou código (padrão: 10 por 60 s) |
| `Database:MigrateOnStartup` | Aplica as migrations ao subir (usado no container) |
| `Email:Provider` | `Smtp` em produção; `File` (grava os e-mails em arquivos) é o padrão em desenvolvimento |
| `Email:LinkBaseUrl` | Endereço do front usado nos links dos e-mails |
| `Email:Smtp:Host`, `Port`, `Security`, `Username`, `Password`, `FromAddress`, `FromName` | SMTP de produção; `Security` é `StartTls` (padrão) ou `SslOnConnect` (`None` só em desenvolvimento) |
| `Signature:Provider` | Assinatura dos documentos médicos: `Psc` (certificado ICP-Brasil em nuvem) ou `Dev` (teste, só em desenvolvimento, padrão lá); vazio fora de desenvolvimento deixa a emissão indisponível |
| `Signature:Psc:BaseUrl`, `ClientId`, `ClientSecret`, `RedirectUri` | PSC credenciado pelo ITI (API padrão `/v0/oauth`); `RedirectUri` é a URL pública de `/api/documents/signature/callback` |
| `Payments:Provider` | Pagamento online das consultas: `MercadoPago` (credenciais de cada clínica, cadastradas pelo admin) ou `Dev` (teste, só em desenvolvimento, padrão lá); vazio fora de desenvolvimento deixa só a baixa manual |
| `Payments:MercadoPago:BaseUrl` | Endereço da API do Mercado Pago (padrão `https://api.mercadopago.com`) |

Em desenvolvimento, guarde a conexão e as chaves com `dotnet user-secrets` no projeto `src/telemed.Api`; em container, use variáveis de ambiente (`Encryption__Key`, `Cors__AllowedOrigins__0` etc.). As chaves de sessão (Data Protection) ficam na tabela `DataProtectionKeys`, cifradas com `Encryption:Key`.

## Implantação

O guia [docs/implantacao.md](docs/implantacao.md) cobre a subida em um servidor com Docker (`deploy/`: Caddy com HTTPS automático, API, front, PostgreSQL e backup diário), a criação da clínica e do primeiro admin pelo comando do operador (`criar-clinica`, `convidar-admin`), backups, atualização e o que precisa estar pronto antes de abrir para pacientes.

## Roadmap

- [x] **Etapa 1:** fundação (solução .NET, PostgreSQL, Identity, perfis, entidades base, multi-clínica)
- [x] **Etapa 2:** registro/login, 2FA, criptografia de campos sensíveis, auditoria e consentimento
  - [x] registro/login
  - [x] 2FA
  - [x] criptografia de campos sensíveis
  - [x] auditoria (trilha só de inclusão com aceites, revogações, publicação de termos, confirmação de e-mail, redefinição de senha, pedidos do titular, cadastro e correção das fichas e visualização do CPF)
  - [x] consentimento (termos versionados por clínica, aceite no cadastro, revogação e re-aceite; o paciente sem consentimento vigente não agenda, não remarca nem entra na teleconsulta)
  - [x] confirmação de e-mail do paciente e recuperação de senha (envio por arquivo em desenvolvimento; o provedor de produção ainda não foi escolhido)
  - [x] pedidos do titular (cópia e exclusão viram pendências para o admin, com prazo de 15 dias; a cópia é baixada pelo paciente na conta, a exclusão anonimiza a conta e guarda a ficha, os aceites e a auditoria, e o admin pode recusar com motivo; a cópia inclui o prontuário finalizado, sem rascunhos, e a lista dos documentos assinados)
- [ ] **Etapa 3:** cadastros de pacientes, médicos e clínica
  - [x] pacientes (ficha com CPF criptografado e mascarado, busca por nome ou CPF inteiro, convite pessoal de 7 dias, cadastro pelo link da clínica com CPF e nascimento, correção e visualização do CPF auditadas)
  - [x] médicos (cadastro e convite pela recepção ou admin, 2FA obrigatório no primeiro acesso, CRM/UF único por clínica, desativação e reativação pelo admin com auditoria)
  - [x] dados da clínica (nome, CNPJ e endereço, alterados só pelo admin, com auditoria)
- [x] **Etapa 4:** agenda e agendamento com lembretes (grade semanal, bloqueios, horários livres, consultas da equipe e do paciente, lembrete por e-mail 24 h antes, telas da equipe e do paciente e Painel com pendências)
- [x] **Etapa 5:** teleconsulta por vídeo (LiveKit próprio, sem gravação; sala de espera 15 min antes, o médico admite e encerra registrando o desfecho; falta o TURN sobre TLS para redes que só liberam a porta 443)
- [x] **Etapa 6:** prontuário eletrônico criptografado e auditado (evolução SOAP por consulta com rascunho, finalização e adendos, resumo clínico versionado, acesso só de médicos com vínculo e cada leitura auditada)
- [ ] **Etapa 7:** receitas e atestados com assinatura digital (em andamento: receita simples, atestado e pedido de exames em PDF com assinatura PAdES pelo certificado ICP-Brasil em nuvem do médico, entrega na conta do paciente e verificação pública por código e QR; falta o contrato com um PSC para a assinatura valer)
- [ ] **Etapa 8:** pagamentos e painel administrativo (em andamento: valores por médico e tipo, pagamento online pelo Mercado Pago na conta de cada clínica, baixa manual, desconto, isenção, estorno automático e teleconsulta que só abre paga, se a clínica quiser; falta o painel administrativo)

## Princípios de privacidade e segurança

- Dados de saúde são dados pessoais sensíveis (LGPD, art. 11); o projeto os trata com esse rigor desde o desenho.
- Consentimento versionado e revogável.
- Criptografia de campos sensíveis e registro de auditoria de acessos (em desenvolvimento).
- Nenhum dado de saúde em logs, URLs ou e-mails.

## Aviso importante

Este software é fornecido como base técnica e **não garante, por si só, conformidade com a LGPD**. A conformidade depende também de processos organizacionais, política de privacidade, definição de bases legais, encarregado (DPO) e validação jurídica por parte de quem o opera. Observe também as normas do CFM sobre telemedicina e prontuário eletrônico.

## Segurança

Encontrou uma vulnerabilidade? colabore com correções e deixe sua sugestão! e-mail: henrique.cric@gmail.com

## Contribuindo

Contribuições são bem-vindas! lembrando que é um projeto público disponível para todos
