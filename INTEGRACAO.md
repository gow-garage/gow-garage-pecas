# Integração entre módulos

Bônus: só depois do primeiro deploy funcionando. **Seu módulo nunca pode quebrar
porque o outro está fora** — esse é o ponto do exercício.

## Como a chamada anda

```
navegador (token do usuário)
   │  GET /orcamentos/api/orcamentos/7/buscar-peca?busca=filtro
   ▼
pods de ORÇAMENTOS ── GET http://gow-garage-pecas-api.pecas.svc/api/pecas?busca=filtro ──► Service gow-garage-pecas-api (ns pecas) ──► pods de PEÇAS
                       Authorization: Bearer <o MESMO token>                 (sem Traefik, sem /pecas,
                       timeout 3 s                                            não sai do cluster)
```

- **Endereço:** `http://gow-garage-<modulo>-api.<modulo>.svc` — Service `gow-garage-pecas-api` no namespace do módulo, porta 80.
  Caminho **sem** o prefixo público: `/api/pecas`, não `/pecas/api/pecas`.
- **Login:** não existe token de serviço — repassa o `Authorization` de quem está
  logado (o outro módulo vê o mesmo usuário nos logs).
- **Rede:** a NetworkPolicy da plataforma libera entrada vinda de namespaces com a
  label `gow-garage/modulo: "true"` (os 5 módulos), do Traefik e do monitoramento.
  Nada para configurar.

## Endereços (ConfigMap `plataforma`, já entra no pod via `envFrom`)

| Variável | Valor | Na configuração .NET |
|---|---|---|
| `Servicos__Pecas` | `http://gow-garage-pecas-api.pecas.svc` | `Servicos:Pecas` |
| `Servicos__Servicos` | `http://gow-garage-servicos-api.servicos.svc` | `Servicos:Servicos` |
| `Servicos__Orcamentos` | `http://gow-garage-orcamentos-api.orcamentos.svc` | `Servicos:Orcamentos` |
| `Servicos__Financeiro` | `http://gow-garage-financeiro-api.financeiro.svc` | `Servicos:Financeiro` |

Nunca escrevam a URL fixa no código.

## Quem chama quem

| Quem chama | Quando | Chamada | Se o outro estiver fora |
|---|---|---|---|
| Orçamentos → Peças | buscar peça | `GET /api/pecas?busca=&veiculoId=` | digitar o item à mão |
| Orçamentos → Serviços | buscar serviço | `GET /api/servicos?busca=` | digitar o item à mão |
| Orçamentos → Peças | ao aprovar | `POST /api/pecas/{refId}/baixa` | aprova assim mesmo + aviso "baixa pendente" |
| Orçamentos → Financeiro | ao aprovar | `POST /api/recebimentos` | aprova assim mesmo + aviso "lançar no financeiro" |

## Em C# — `OutrosModulos` (pronto em `src/Api/Plataforma/`)

Já faz: URL de `Servicos__<Modulo>`, **timeout de 3 s**, **repassa o token**, log de
aviso e **nunca lança exceção** — devolve `Resposta<T>(Ok, Dados, Status, Aviso)`.

```csharp
public record PecaResumo(int Id, string Codigo, string Nome, decimal PrecoVenda, int Quantidade);
// O tipo NÃO pode se chamar "Pagina": teria uma propriedade com o próprio nome (CS0542).
public record ListaPaginada<T>(List<T> Itens, int Pagina, int Tamanho, int Total);

app.MapGet("/api/orcamentos/buscar-peca", async (string busca, OutrosModulos outros) =>
{
    var r = await outros.GetAsync<ListaPaginada<PecaResumo>>("pecas", $"api/pecas?busca={Uri.EscapeDataString(busca)}");
    return r.Ok
        ? Results.Ok(new { itens = r.Dados!.Itens, aviso = (string?)null })
        : Results.Ok(new { itens = Array.Empty<PecaResumo>(), aviso = "Peças fora do ar — digite o item." });
});

// POST com corpo
var baixa = await outros.PostAsync<object>("pecas", $"api/pecas/{refId}/baixa", new { quantidade = 2 });
if (!baixa.Ok) avisos.Add($"Baixa de estoque pendente: {baixa.Aviso}");
```

Pronto para testar: `GET /api/exemplo/chamar/{modulo}` (em `src/Api/Exemplo/`) chama o
`/api/exemplo` de outro módulo e mostra `ok`/`aviso`.

No front, mostrem o aviso (a lib já tem o estilo):

```js
const r = await api(`api/orcamentos/buscar-peca?busca=${encodeURIComponent(texto)}`)
if (r.aviso) avisoEl.innerHTML = `<div class="gg-alerta">${r.aviso}</div>`
```

## Testar de dentro do cluster (sem kubectl? peça para a organização)

```bash
# um pod temporário no namespace orcamentos (a organização roda isso)
kubectl -n orcamentos run teste --rm -it --image=curlimages/curl -- sh
TOKEN=...   # copie do navegador: localStorage "gowgarage.token" (F12 > Application)
curl -s -H "Authorization: Bearer $TOKEN" http://gow-garage-pecas-api.pecas.svc/api/pecas?busca=filtro
curl -s http://gow-garage-pecas-api.pecas.svc/healthz      # anônimo
```

Do seu notebook, pelo caminho público (mesmo token):

```bash
curl -s -H "Authorization: Bearer $TOKEN" https://garage.gowsolucoes.dev/pecas/api/pecas?busca=filtro
```

## Simular o outro fora do ar
O grupo dono escala para 0 pelo Git (`replicas: 0`) ou vocês testam local: no
`docker compose` só existe o seu módulo, então qualquer chamada a outro responde
`ok: false` + `aviso` — é o comportamento esperado.
