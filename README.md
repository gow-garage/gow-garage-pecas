# Gow Garage — Peças (`pecas`) · grupo 1

Repositório do **grupo 1** no hands-on de Kubernetes do **Gow Academy**. Vocês vão
colocar no ar o módulo **Peças** do **Gow Garage** (sistema de oficina
mecânica) num cluster Kubernetes de verdade, montado em 3 notebooks no escritório,
usando **GitOps**: vocês só dão `git push` — ninguém roda `kubectl`.

| Leia | Para quê |
|---|---|
| **[GOW-GARAGE.md](GOW-GARAGE.md)** | o produto: tabelas, endpoints e telas do módulo `pecas` |
| [DEPLOY.md](DEPLOY.md) | como o push vira pods no cluster, Argo CD, rollback, erros comuns |
| [DESENVOLVIMENTO-LOCAL.md](DESENVOLVIMENTO-LOCAL.md) | rodar API + banco + front no seu notebook |
| [INTEGRACAO.md](INTEGRACAO.md) | chamar a API de outro módulo (desafio extra) |
| [LOGS-E-METRICAS.md](LOGS-E-METRICAS.md) | ver logs e gráficos do módulo no Grafana |

## Endereços do módulo

| | |
|---|---|
| **Tela (pública)** | **https://garage.gowsolucoes.dev/pecas/** |
| Tela (rede do escritório) | http://garage.172.17.1.45.nip.io/pecas/ |
| API | `https://garage.gowsolucoes.dev/pecas/api/...` |
| Swagger | https://garage.gowsolucoes.dev/pecas/swagger |
| Endereço **interno** (outros módulos chamam) | `http://gow-garage-pecas-api.pecas.svc` |
| Login no portal | https://garage.gowsolucoes.dev/ — usuário `grupo1` |
| Argo CD (só escritório) | http://argocd.172.17.1.45.nip.io — usuário `pecas` |
| Grafana (só escritório) | http://grafana.172.17.1.45.nip.io — sem login (somente leitura) |

Senhas: com a organização (papel ou mensagem direta).

## Como tudo se encaixa

```
 vocês ── git push ──► GitHub (gow-garage-pecas)
                          │ Actions: build da imagem (front + API)
                          ▼
                 ghcr.io  ghcr.io/gow-garage/gow-garage-pecas:<commit>
                          │ Actions grava a tag nova em k8s/kustomization.yaml
                          ▼
                 Argo CD (no cluster) lê k8s/ e aplica no namespace "pecas"
                          ▼
 navegador ─► Traefik ─► Ingress /pecas ─► Service "gow-garage-pecas-api" :80 ─► pods :8080
                │                                                  │
                └─ remove o prefixo /pecas                     ├─ valida o login (JWT do portal)
                                                                   └─ banco Postgres "db" (só de vocês)
```

## Checklist do dia

- [ ] **0. Acesso** — alguém do grupo com o repo clonado e permissão de push:
      `git clone https://github.com/gow-garage/gow-garage-pecas.git`
- [ ] **1. Entender o módulo** — ler o `pecas` no [GOW-GARAGE.md](GOW-GARAGE.md) (5 min).
- [ ] **2. Primeiro deploy (o mais importante!)** — sem mudar código:
  - [ ] copiar o gabarito: `cp exemplos/deployment.yaml exemplos/service.yaml k8s/`
        (ou escrever os seus — o desafio — seguindo o [contrato](#contrato-o-que-a-plataforma-espera));
  - [ ] descomentar `deployment.yaml` e `service.yaml` em `k8s/kustomization.yaml`;
  - [ ] `git add -A && git commit -m "primeiro deploy" && git push`;
  - [ ] Argo CD: Application **`pecas`** fica *Synced* e *Healthy* (até ~3 min);
  - [ ] abrir **https://garage.gowsolucoes.dev/pecas/** — aparece "Módulo pecas" com as tabelas do banco.
- [ ] **3. Código** — trocar `src/Api/Exemplo/` e `frontend/` pelo módulo de vocês.
      Cada push na `main` gera imagem nova e o Argo CD atualiza sozinho.
- [ ] **4. Bônus Kubernetes** — escalar réplicas pelo Git; quebrar o deploy de propósito
      e ver no Argo CD; voltar com `git revert` ([DEPLOY.md](DEPLOY.md#rollback)).
- [ ] **5. Bônus integração** — chamar outro módulo ([INTEGRACAO.md](INTEGRACAO.md)).

## Contrato (o que a plataforma espera)

| Item | Valor |
|---|---|
| Namespace | `pecas` (criado pela plataforma) |
| Service | nome **`gow-garage-pecas-api`**, porta **80** → `targetPort` **8080** (o Ingress e os outros módulos usam esse nome) |
| Labels dos pods | `app.kubernetes.io/name: api` e `app.kubernetes.io/part-of: gow-garage` |
| Porta do container | **8080**, nomeada **`http`** (o Prometheus coleta por ela) |
| Imagem no Deployment | `image: app` (o kustomize troca pela do GHCR) |
| Health check | `GET /healthz` → 200 (readiness e liveness) |
| Configuração | `envFrom` do ConfigMap **`plataforma`** (JWT, URLs dos módulos, `Modulo`) |
| Banco | Secret **`gow-garage-pecas-db-app`** → `ConnectionStrings__Default` |
| Ambiente | `ASPNETCORE_ENVIRONMENT=Production` |
| Rotas da app | front em `/`, API em `/api/...` (o Traefik já tirou o `/pecas`) |
| Front | chamadas relativas: `api('api/...')` da lib `gow-garage-ui` |
| Login | todo `/api/**` exige token do portal (já pronto em `src/Api/Plataforma/`) |

### Banco de dados (já existe, já tem as tabelas)

Postgres exclusivo do módulo, Service `gow-garage-pecas-db-rw:5432`, banco `app`, dono `app`.
As tabelas do §8 do contrato **já foram criadas** (ver [GOW-GARAGE.md](GOW-GARAGE.md)) —
**não criem tabelas nem migrations** (podem adicionar colunas/tabelas se precisarem).

| Chave do Secret `gow-garage-pecas-db-app` | Conteúdo |
|---|---|
| `host` / `port` | `gow-garage-pecas-db-rw` / `5432` |
| `dbname` | `app` |
| `user` / `password` | usuário dono do banco |
| `uri` | `postgresql://...` completa |

### Limites do namespace
ResourceQuota da plataforma (o banco conta). Sem `LoadBalancer`/`NodePort` — tudo
entra pelo Ingress. Sem kubectl: o que estiver na `main` é o que roda.

## Estrutura

```
src/Api/
  Program.cs              2 linhas de plataforma + os endpoints de vocês
  Plataforma/             PRONTO — JWT, logs, /metrics, /healthz, /swagger, banco, OutrosModulos
  Exemplo/                exemplo para TROCAR pelo módulo (banco, usuário logado, log, integração)
frontend/                 Vite + gow-garage-ui (<gow-garage-shell>, api(), usuario())
k8s/
  ingress.yaml            PLATAFORMA — não alterar
  kustomization.yaml      o que o Argo CD aplica + imagem (newTag = Actions)
exemplos/                 gabarito: deployment.yaml + service.yaml
dados/dump.sql            o mesmo banco do cluster, para o docker compose
dev-keys/                 chaves SÓ DE DEV (token local)
scripts/gerar-token-dev.sh
docker-compose.yml        Postgres + API para desenvolvimento local
Dockerfile                UMA imagem: front + API, porta 8080, não-root
.github/workflows/release.yml   build -> GHCR -> nova tag em k8s/
```

## Regras do jogo

1. **Não alterem `k8s/ingress.yaml` nem `src/Api/Plataforma/`** (a menos que saibam o que estão fazendo).
2. **Nada de segredo no Git.** Banco vem do Secret `gow-garage-pecas-db-app`; JWT do ConfigMap `plataforma`.
   As `dev-keys/` são públicas de propósito e não valem no cluster.
3. **GitOps:** mudança feita direto no cluster é desfeita pelo Argo CD.
4. **Não editem `newTag`** em `k8s/kustomization.yaml` — é do GitHub Actions.
5. **Cada módulo funciona sozinho** — integração é bônus e tem que tolerar o outro fora do ar.

## Se travar

| Sintoma | Onde olhar |
|---|---|
| Actions vermelho | aba **Actions** do repo → log do passo que falhou ([DEPLOY.md](DEPLOY.md#erros-comuns)) |
| Argo CD *OutOfSync*/*Degraded* | clicar no recurso com problema → **Events** / **Logs** |
| `ImagePullBackOff` | pacote do GHCR privado ou tag errada ([DEPLOY.md](DEPLOY.md#erros-comuns)) |
| `CrashLoopBackOff` | logs do pod no Argo CD — quase sempre env faltando (`plataforma` ou `gow-garage-pecas-db-app`) |
| 404 em `/pecas/` | Service não se chama `gow-garage-pecas-api`, porta errada ou pods sem a label `app.kubernetes.io/name: api` |
| 401 na API | sem login/token vencido — entre de novo pelo portal |
| 503 | pods não estão *Ready*: veja a readinessProbe e o `/healthz` |
| Nada disso | `exemplos/` é o gabarito; chamem a organização 🙋 |
