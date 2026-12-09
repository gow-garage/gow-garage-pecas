// =============================================================================
// Módulo Peças (GOW-GARAGE.md §1): estoque de peças e em quais veículos cada uma serve.
//
//   GET  /api/pecas?busca=&categoria=&veiculoId=&estoqueBaixo=&pagina=1&tamanho=20
//   GET  /api/pecas/{id}                 detalhe + veículos compatíveis
//   POST /api/pecas  ·  PUT /api/pecas/{id}   (PUT sem "quantidade" mantém o estoque)
//   POST /api/pecas/{id}/baixa {quantidade}   409 se não houver estoque
//   GET  /api/pecas/estoque-baixo        quantidade < estoque_minimo
//   GET  /api/pecas/categorias           para o filtro da tela
//   GET  /api/veiculos?busca=            para o filtro da tela
//
// O formato da lista ({itens, pagina, tamanho, total} com id, codigo, nome,
// precoVenda, quantidade) é usado pelo módulo Orçamentos — não renomear.
// Gravações: só admin e grupo (convidado = plateia, só leitura).
// =============================================================================
using System.Text.Json.Serialization;
using Dapper;
using Microsoft.AspNetCore.Authorization;
using Npgsql;

namespace Api.Pecas;

public record Peca(int Id, string Codigo, string Nome, string? Categoria, string? Marca,
    decimal PrecoCusto, decimal PrecoVenda, int Quantidade, int EstoqueMinimo)
{
    public bool EstoqueBaixo => Quantidade < EstoqueMinimo;

    // Só no detalhe (GET /api/pecas/{id}); na lista não aparece.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<Veiculo>? Veiculos { get; init; }
}

public record Veiculo(int Id, string Marca, string Modelo, int? AnoInicio, int? AnoFim, string? CodigoFipe);

// Campos anuláveis: campo ausente no JSON vira null (e não 0), para a validação pegar.
public record PecaRequest(string? Codigo, string? Nome, string? Categoria, string? Marca,
    decimal? PrecoCusto, decimal? PrecoVenda, int? Quantidade, int? EstoqueMinimo);

public record BaixaRequest(int Quantidade);

public static class PecasEndpoints
{
    private const string Colunas =
        "p.id, p.codigo, p.nome, p.categoria, p.marca, p.preco_custo, p.preco_venda, p.quantidade, p.estoque_minimo";

    private static readonly AuthorizationPolicy PodeGravar =
        new AuthorizationPolicyBuilder().RequireRole("admin", "grupo").Build();

    public static void MapPecas(this WebApplication app)
    {
        var pecas = app.MapGroup("/api/pecas").WithTags("Peças");

        // Filtros numéricos chegam como TEXTO: quem chama costuma mandar "veiculoId=" vazio
        // (é assim que a URL aparece no contrato). Com int? direto o ASP.NET recusa o vazio
        // com 400, e Orçamentos mostraria "Peças fora do ar". Vazio = sem filtro; lixo = 400.
        // estoqueBaixo=true (extra, usado pela tela): combina com os outros filtros
        pecas.MapGet("", async (NpgsqlDataSource db, string? busca, string? categoria, string? veiculoId,
            string? estoqueBaixo, string? pagina, string? tamanho) =>
        {
            var erros = new Dictionary<string, string[]>();
            var veiculo = Ler<int>(veiculoId, nameof(veiculoId), erros);
            var baixo = Ler<bool>(estoqueBaixo, nameof(estoqueBaixo), erros);
            var pag = Ler<int>(pagina, nameof(pagina), erros);
            var tam = Ler<int>(tamanho, nameof(tamanho), erros);
            if (erros.Count > 0) return Results.ValidationProblem(erros, title: "Dados inválidos");

            return await Listar(db, busca, categoria, veiculo, baixo ?? false, pag ?? 1, tam ?? 20);
        });

        pecas.MapGet("/estoque-baixo", async (NpgsqlDataSource db, string? pagina, string? tamanho) =>
        {
            var erros = new Dictionary<string, string[]>();
            var pag = Ler<int>(pagina, nameof(pagina), erros);
            var tam = Ler<int>(tamanho, nameof(tamanho), erros);
            if (erros.Count > 0) return Results.ValidationProblem(erros, title: "Dados inválidos");

            return await Listar(db, null, null, null, soEstoqueBaixo: true, pag ?? 1, tam ?? 20);
        });

        pecas.MapGet("/categorias", async (NpgsqlDataSource db) =>
        {
            await using var conexao = await db.OpenConnectionAsync();
            return Results.Ok(await conexao.QueryAsync<string>(
                "select distinct categoria from pecas where categoria is not null order by categoria"));
        });

        pecas.MapGet("/{id:int}", async (int id, NpgsqlDataSource db) =>
        {
            await using var conexao = await db.OpenConnectionAsync();
            var peca = await conexao.QuerySingleOrDefaultAsync<Peca>(
                $"select {Colunas} from pecas p where p.id = @id", new { id });
            if (peca is null) return Results.NotFound();

            var veiculos = await conexao.QueryAsync<Veiculo>(
                "select v.id, v.marca, v.modelo, v.ano_inicio, v.ano_fim, v.codigo_fipe " +
                "from veiculos v join aplicacoes a on a.veiculo_id = v.id " +
                "where a.peca_id = @id order by v.marca, v.modelo, v.ano_inicio", new { id });
            return Results.Ok(peca with { Veiculos = veiculos.ToList() });
        });

        pecas.MapPost("", async (PecaRequest req, NpgsqlDataSource db, ILogger<Program> log) =>
        {
            var erros = Validar(req);
            if (erros.Count > 0) return Results.ValidationProblem(erros, title: "Dados inválidos");

            var dados = Normalizar(req);
            try
            {
                await using var conexao = await db.OpenConnectionAsync();
                var peca = await conexao.QuerySingleAsync<Peca>(
                    "insert into pecas as p (codigo, nome, categoria, marca, preco_custo, preco_venda, quantidade, estoque_minimo) " +
                    "values (@Codigo, @Nome, @Categoria, @Marca, @PrecoCusto, @PrecoVenda, @Quantidade, @EstoqueMinimo) " +
                    $"returning {Colunas}", dados);
                log.LogInformation("Peça {PecaId} cadastrada: {Codigo}", peca.Id, peca.Codigo);
                return Results.Created($"/api/pecas/{peca.Id}", peca);
            }
            catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation)
            {
                return CodigoDuplicado(dados.Codigo);
            }
        }).RequireAuthorization(PodeGravar);

        pecas.MapPut("/{id:int}", async (int id, PecaRequest req, NpgsqlDataSource db, ILogger<Program> log) =>
        {
            var erros = Validar(req);
            if (erros.Count > 0) return Results.ValidationProblem(erros, title: "Dados inválidos");

            var dados = Normalizar(req);
            try
            {
                await using var conexao = await db.OpenConnectionAsync();
                // quantidade ausente = mantém a atual. Assim editar preço/nome não desfaz
                // uma baixa feita enquanto o formulário estava aberto (ex.: Orçamentos aprovando).
                var peca = await conexao.QuerySingleOrDefaultAsync<Peca>(
                    "update pecas as p set codigo = @Codigo, nome = @Nome, categoria = @Categoria, marca = @Marca, " +
                    "preco_custo = @PrecoCusto, preco_venda = @PrecoVenda, " +
                    "quantidade = coalesce(@Quantidade, p.quantidade), estoque_minimo = @EstoqueMinimo " +
                    $"where p.id = @id returning {Colunas}",
                    new { id, dados.Codigo, dados.Nome, dados.Categoria, dados.Marca,
                          dados.PrecoCusto, dados.PrecoVenda, req.Quantidade, dados.EstoqueMinimo });
                if (peca is null) return Results.NotFound();
                log.LogInformation("Peça {PecaId} alterada: {Codigo}", peca.Id, peca.Codigo);
                return Results.Ok(peca);
            }
            catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation)
            {
                return CodigoDuplicado(dados.Codigo);
            }
        }).RequireAuthorization(PodeGravar);

        // Baixa atômica: o "where quantidade >= @quantidade" garante que duas baixas ao mesmo
        // tempo (2 réplicas, Orçamentos aprovando) nunca deixam o estoque negativo.
        pecas.MapPost("/{id:int}/baixa", async (int id, BaixaRequest req, NpgsqlDataSource db, ILogger<Program> log) =>
        {
            if (req.Quantidade <= 0)
                return Results.ValidationProblem(new Dictionary<string, string[]>
                    { ["quantidade"] = ["deve ser maior que zero"] }, title: "Dados inválidos");

            await using var conexao = await db.OpenConnectionAsync();
            var peca = await conexao.QuerySingleOrDefaultAsync<Peca>(
                "update pecas as p set quantidade = quantidade - @quantidade " +
                $"where p.id = @id and p.quantidade >= @quantidade returning {Colunas}",
                new { id, quantidade = req.Quantidade });
            if (peca is not null)
            {
                log.LogInformation("Baixa de {Quantidade} na peça {PecaId}; restam {Restante}",
                    req.Quantidade, id, peca.Quantidade);
                return Results.Ok(peca);
            }

            var atual = await conexao.QuerySingleOrDefaultAsync<int?>(
                "select quantidade from pecas where id = @id", new { id });
            if (atual is null) return Results.NotFound();

            log.LogWarning("Estoque insuficiente na peça {PecaId}: tem {Atual}, pediu {Pedido}",
                id, atual, req.Quantidade);
            return Results.Problem(title: "Estoque insuficiente",
                detail: $"Peça {id} tem {atual} unidade(s); pedido de {req.Quantidade}.", statusCode: 409);
        }).RequireAuthorization(PodeGravar);

        app.MapGet("/api/veiculos", async (NpgsqlDataSource db, string? busca) =>
        {
            await using var conexao = await db.OpenConnectionAsync();
            var veiculos = await conexao.QueryAsync<Veiculo>(
                "select id, marca, modelo, ano_inicio, ano_fim, codigo_fipe from veiculos " +
                "where @busca::text is null or (marca || ' ' || modelo) ilike '%' || @busca || '%' " +
                "order by marca, modelo, ano_inicio",
                new { busca = Limpar(busca) });
            return Results.Ok(new { itens = veiculos });
        }).WithTags("Peças");
    }

    private static async Task<IResult> Listar(NpgsqlDataSource db, string? busca, string? categoria,
        int? veiculoId, bool soEstoqueBaixo, int pagina, int tamanho)
    {
        pagina = Math.Max(1, pagina);
        tamanho = Math.Clamp(tamanho, 1, 100);

        const string filtro = """
            where (@busca::text is null or p.nome ilike '%' || @busca || '%' or p.codigo ilike '%' || @busca || '%')
              and (@categoria::text is null or p.categoria = @categoria)
              and (@veiculoId::int is null or exists
                    (select 1 from aplicacoes a where a.peca_id = p.id and a.veiculo_id = @veiculoId))
              and (not @soEstoqueBaixo or p.quantidade < p.estoque_minimo)
            """;
        var parametros = new
        {
            busca = Limpar(busca), categoria = Limpar(categoria), veiculoId, soEstoqueBaixo,
            tamanho, offset = (pagina - 1) * tamanho,
        };

        await using var conexao = await db.OpenConnectionAsync();
        var itens = await conexao.QueryAsync<Peca>(
            $"select {Colunas} from pecas p {filtro} order by p.nome, p.marca, p.id limit @tamanho offset @offset",
            parametros);
        var total = await conexao.ExecuteScalarAsync<long>($"select count(*) from pecas p {filtro}", parametros);

        return Results.Ok(new { itens, pagina, tamanho, total });
    }

    private static Dictionary<string, string[]> Validar(PecaRequest r)
    {
        var erros = new Dictionary<string, string[]>();
        if (string.IsNullOrWhiteSpace(r.Codigo)) erros["codigo"] = ["obrigatório"];
        if (string.IsNullOrWhiteSpace(r.Nome)) erros["nome"] = ["obrigatório"];
        if (r.PrecoVenda is null) erros["precoVenda"] = ["obrigatório"];
        else if (r.PrecoVenda < 0) erros["precoVenda"] = ["não pode ser negativo"];
        if (r.PrecoCusto < 0) erros["precoCusto"] = ["não pode ser negativo"];
        if (r.Quantidade < 0) erros["quantidade"] = ["não pode ser negativa"];
        if (r.EstoqueMinimo < 0) erros["estoqueMinimo"] = ["não pode ser negativo"];
        return erros;
    }

    // Depois de Validar: tira espaços e põe 0 nos números opcionais que não vieram.
    private static PecaRequest Normalizar(PecaRequest r) => new(
        r.Codigo!.Trim(), r.Nome!.Trim(), Limpar(r.Categoria), Limpar(r.Marca),
        r.PrecoCusto ?? 0, r.PrecoVenda, r.Quantidade ?? 0, r.EstoqueMinimo ?? 0);

    private static string? Limpar(string? texto) => string.IsNullOrWhiteSpace(texto) ? null : texto.Trim();

    // Parâmetro de query opcional: vazio/ausente -> null; inválido -> registra o erro (400).
    private static T? Ler<T>(string? texto, string campo, Dictionary<string, string[]> erros)
        where T : struct, IParsable<T>
    {
        if (string.IsNullOrWhiteSpace(texto)) return null;
        if (T.TryParse(texto.Trim(), null, out var valor)) return valor;
        erros[campo] = [typeof(T) == typeof(bool) ? "deve ser true ou false" : "deve ser um número inteiro"];
        return null;
    }

    private static IResult CodigoDuplicado(string? codigo) =>
        Results.Problem(title: "Código já cadastrado",
            detail: $"Já existe uma peça com o código {codigo}.", statusCode: 409);
}
