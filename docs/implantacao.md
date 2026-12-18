# Implantação

Como colocar o Telemed no ar em um servidor com Docker. O conjunto fica em `deploy/` e sobe seis containers:

| Container | Papel |
|---|---|
| `edge` | Caddy: HTTPS automático (Let's Encrypt), HSTS e roteamento: `/api` e `/health` para a API, `/rtc` para o vídeo, o resto para o front |
| `api` | API (.NET), aplica as migrations ao subir |
| `web` | Front (nginx sem privilégios, só arquivos estáticos, com CSP) |
| `livekit` | Vídeo da teleconsulta (LiveKit, sem gravação). Abre só as portas de mídia: TCP 7881 e UDP 7882 |
| `db` | PostgreSQL 16, sem porta aberta no servidor |
| `backup` | `pg_dump` diário, guardado por `BACKUP_RETENTION_DAYS` dias |

Este guia cobre a parte técnica. A conformidade com a LGPD depende também da operação (veja "Antes de abrir para pacientes").

## Requisitos

- Servidor Linux com Docker Engine e o plugin Compose, portas 80 e 443 abertas, e TCP 7881 e UDP 7882 para o vídeo da teleconsulta.
- Um domínio (ex.: `telemed.suaclinica.com.br`) apontado (registro A/AAAA) para o servidor.
- Uma conta SMTP de um provedor de e-mail transacional. O domínio do remetente precisa de SPF, DKIM e DMARC: sem eles, os convites caem no spam ou são recusados.
- Os dois repositórios clonados lado a lado:

```bash
git clone https://github.com/HnriqueGNS/telemed.git
git clone https://github.com/HnriqueGNS/telemed-web.git
```

## 1. Configurar

```bash
cd telemed/deploy
cp env.example .env
chmod 600 .env
openssl rand -base64 32   # ENCRYPTION_KEY
openssl rand -base64 32   # ENCRYPTION_HMAC_KEY
openssl rand -base64 24   # POSTGRES_PASSWORD
docker run --rm livekit/livekit-server:v1.14.1 generate-keys   # LIVEKIT_API_KEY e LIVEKIT_API_SECRET
```

Preencha o `.env` (cada variável está explicada no arquivo). Guarde uma cópia das duas chaves de criptografia **fora do servidor**, em um cofre de senhas: sem elas, os dados sensíveis do banco e dos backups ficam ilegíveis. Nunca troque as chaves depois de entrar com dados.

## 2. Subir

```bash
docker compose up -d --build
docker compose ps
docker compose logs api --tail 50
curl -s https://SEU_DOMINIO/health   # {"status":"ok"}
```

Na primeira subida, com o banco vazio, o log da API mostra um erro do EF ao consultar `__EFMigrationsHistory`: é esperado, a tabela é criada logo em seguida pelas migrations.

A API não sobe se faltar configuração: chaves de criptografia, SMTP (host, remetente, TLS) ou o endereço dos links dos e-mails. O erro aparece no log da API.

## 3. Criar a clínica e o primeiro admin

A criação de clínica é um comando de quem opera o servidor; não existe endpoint público para isso.

```bash
docker compose exec api dotnet telemed.Api.dll criar-clinica \
  --nome "Clínica Exemplo" --cnpj 00.000.000/0000-00 \
  --admin-nome "Nome Sobrenome" --admin-email admin@suaclinica.com.br
```

O comando mostra o id da clínica e envia o convite por e-mail (o link não aparece na saída). O CNPJ é opcional. Para reenviar o convite de um admin que ainda não criou a senha, ou para convidar outro admin:

```bash
docker compose exec api dotnet telemed.Api.dll convidar-admin \
  --clinica ID_DA_CLINICA --nome "Nome Sobrenome" --email admin@suaclinica.com.br
```

Depois, o admin:

1. abre o convite, cria a senha e configura a verificação em duas etapas (obrigatória);
2. em **Pacientes e médicos → Clínica**, publica os Termos de Uso e a Política de Privacidade aprovados pela clínica (sem eles, nenhum paciente consegue criar o acesso) e confere os dados da clínica;
3. em **Médicos**, cadastra e convida os médicos;
4. em **Pacientes**, cadastra os pacientes ou divulga o link de cadastro da clínica.

## Backups

O container `backup` grava uma cópia por dia no volume `telemed_backups`. As cópias têm dados pessoais (nomes, e-mails) em claro e os campos sensíveis cifrados: trate-as como dados sensíveis. Leve-as para fora do servidor (armazenamento com criptografia e acesso restrito) e, separadamente, guarde as chaves.

```bash
# Listar e copiar para fora
docker compose exec backup ls -lh /backups
docker compose cp backup:/backups/telemed-AAAAMMDD-HHMMSS.dump ./

# Restaurar (apaga os dados atuais do banco): pare a API antes
docker compose stop api
docker compose cp ./telemed-AAAAMMDD-HHMMSS.dump db:/tmp/restaurar.dump
docker compose exec db pg_restore -U telemed -d telemed --clean --if-exists /tmp/restaurar.dump
docker compose start api
```

Teste a restauração em outro servidor antes de precisar dela, com as mesmas chaves no `.env`.

## Atualizar

```bash
docker compose exec backup sh -c 'pg_dump -h db -U telemed -Fc telemed > /backups/telemed-antes-de-atualizar.dump'
cd .. && git pull && cd ../telemed-web && git pull && cd ../telemed/deploy
docker compose up -d --build
docker compose logs api --tail 50
```

As migrations rodam ao subir a API. Faça a cópia antes: uma migration não se desfaz sozinha.

## Logs

`docker compose logs <container>`. Cada container guarda até 5 arquivos de 10 MB. A API não registra dados de saúde, CPF, e-mails, links nem tokens; os acessos e as alterações ficam na trilha de auditoria do banco.

## Antes de abrir para pacientes

O software sozinho não garante conformidade com a LGPD nem com as normas do CFM. Antes de usar com dados reais:

- Termos de Uso e Política de Privacidade revisados juridicamente, com as bases legais definidas.
- Encarregado (DPO) indicado e canal de contato publicado.
- Contratos de operador com os provedores de hospedagem e de e-mail, de preferência com dados no Brasil.
- Relatório de impacto (RIPD) para o tratamento de dados de saúde.
- Cópias de segurança fora do servidor, restauração testada e chaves guardadas em cofre.
- Acesso ao servidor restrito (chave SSH, sem senha), sistema atualizado e firewall só com 22, 80, 443, 7881 (TCP) e 7882 (UDP).

## Limitações conhecidas

- Não há cadastro de usuários da recepção pela tela: por enquanto, o admin faz o trabalho da recepção.
- Receitas, atestados e pedidos de exames só são emitidos com um PSC configurado (`SIGNATURE_PROVIDER=Psc` e as variáveis `PSC_*` no `.env`), o que exige contrato com o prestador. Sem ele, a emissão fica indisponível e o restante funciona.
- Pagamento online só com `PAYMENTS_PROVIDER=MercadoPago` no `.env` e as credenciais da conta Mercado Pago de cada clínica (Dados da clínica > Pagamentos), com a URL do webhook mostrada ali cadastrada no Mercado Pago. Sem isso, a recepção registra os pagamentos no balcão. A integração ainda não foi homologada com uma conta real.
- Vídeo em redes muito restritas: quem só consegue sair pela porta 443 (algumas redes corporativas) não conecta a mídia. Resolver isso pede um TURN sobre TLS (o LiveKit tem um embutido, com certificado e domínio próprios), que ainda não está configurado.
