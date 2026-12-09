import './token-dev.js' // primeiro: token de dev (só no npm run dev)
import { api, usuario } from 'gow-garage-ui'
import './estilo.css'

// Chamadas SEMPRE relativas e sem "/" no começo: api('api/...') vira /pecas/api/...
// no cluster e /api/... no npm run dev (proxy para a API local).
const $ = (id) => document.getElementById(id)
const TAMANHO = 20

// Texto do banco vai para o HTML sempre escapado
const esc = (v) =>
  String(v ?? '').replace(/[&<>"']/g, (c) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' })[c])
const dinheiro = new Intl.NumberFormat('pt-BR', { style: 'currency', currency: 'BRL' })
const alerta = (tipo, html) => `<div class="gg-alerta gg-alerta-${tipo}">${html}</div>`
const textoErro = (erro) => esc(erro.message) + (erro.dados?.detail ? ` — ${esc(erro.dados.detail)}` : '')

// convidado (plateia) só consulta; a API também barra (403)
const podeGravar = ['admin', 'grupo'].includes(usuario()?.role)
$('nova').hidden = !podeGravar

const estado = { pagina: 1, total: 0 }
let pecasDaPagina = []
let editandoId = null
let quantidadeCarregada = null // para não reenviar um estoque velho (ver salvar)

// ---------------------------------------------------------------- filtros
async function carregarFiltros() {
  const [veiculos, categorias] = await Promise.all([api('api/veiculos'), api('api/pecas/categorias')])

  const porMarca = new Map()
  for (const v of veiculos.itens) porMarca.set(v.marca, [...(porMarca.get(v.marca) ?? []), v])
  $('veiculo').innerHTML +=
    [...porMarca]
      .map(([marca, lista]) => `<optgroup label="${esc(marca)}">${lista
        .map((v) => `<option value="${v.id}">${esc(`${v.marca} ${v.modelo} (${v.anoInicio ?? '?'}–${v.anoFim ?? 'atual'})`)}</option>`)
        .join('')}</optgroup>`)
      .join('')

  const opcoes = categorias.map((c) => `<option value="${esc(c)}">${esc(c)}</option>`).join('')
  $('categoria').innerHTML += opcoes
  $('lista-categorias').innerHTML = opcoes
}

async function atualizarContagemBaixo() {
  const r = await api('api/pecas/estoque-baixo?tamanho=1')
  $('qtd-baixo').textContent = r.total
  $('qtd-baixo').hidden = r.total === 0
}

// ---------------------------------------------------------------- lista
// Filtros trocados rápido disparam várias consultas: só a última pode desenhar a lista
let ultimaConsulta = 0

async function carregarLista() {
  const minha = ++ultimaConsulta
  const q = new URLSearchParams({ pagina: estado.pagina, tamanho: TAMANHO })
  if ($('veiculo').value) q.set('veiculoId', $('veiculo').value)
  if ($('busca').value.trim()) q.set('busca', $('busca').value.trim())
  if ($('categoria').value) q.set('categoria', $('categoria').value)
  if ($('so-baixo').checked) q.set('estoqueBaixo', 'true')

  try {
    const r = await api(`api/pecas?${q}`)
    if (minha !== ultimaConsulta) return // chegou depois de uma consulta mais nova
    pecasDaPagina = r.itens
    estado.total = r.total
    desenharLista()
  } catch (erro) {
    $('linhas').innerHTML = ''
    $('mensagem').innerHTML = alerta('erro', `Erro ao carregar as peças: ${textoErro(erro)}`)
  }
}

function desenharLista() {
  $('linhas').innerHTML = pecasDaPagina.length
    ? pecasDaPagina.map(linha).join('')
    : `<tr><td colspan="7" class="gg-vazio">Nenhuma peça encontrada com esses filtros.</td></tr>`

  const inicio = estado.total ? (estado.pagina - 1) * TAMANHO + 1 : 0
  const fim = Math.min(estado.pagina * TAMANHO, estado.total)
  $('resumo').textContent = `${inicio}–${fim} de ${estado.total} peças`
  $('anterior').disabled = estado.pagina <= 1
  $('proxima').disabled = fim >= estado.total
}

function linha(p) {
  const estoque = p.estoqueBaixo
    ? `<span class="gg-badge gg-badge-alerta" title="mínimo ${p.estoqueMinimo}">${p.quantidade} · baixo</span>`
    : `${p.quantidade}`
  const acoes = podeGravar
    ? `<button class="gg-btn gg-btn-secundario gg-btn-pequeno" data-editar="${p.id}">Editar</button>
       <button class="gg-btn gg-btn-secundario gg-btn-pequeno" data-baixa="${p.id}">Baixa</button>`
    : `<button class="gg-btn gg-btn-secundario gg-btn-pequeno" data-editar="${p.id}">Ver</button>`
  return `<tr class="${p.estoqueBaixo ? 'estoque-baixo' : ''}">
      <td><code>${esc(p.codigo)}</code></td>
      <td>${esc(p.nome)}</td>
      <td>${esc(p.categoria)}</td>
      <td>${esc(p.marca)}</td>
      <td class="gg-num gg-dinheiro">${dinheiro.format(p.precoVenda)}</td>
      <td class="gg-num">${estoque}</td>
      <td class="acoes">${acoes}</td>
    </tr>`
}

function recarregarDoInicio() {
  estado.pagina = 1
  carregarLista()
}

// ---------------------------------------------------------------- baixa
async function darBaixa(id) {
  const peca = pecasDaPagina.find((p) => p.id === id)
  const texto = prompt(`Baixa de estoque — ${peca.codigo}\n${peca.nome}\nEm estoque: ${peca.quantidade}\n\nQuantidade:`, '1')
  if (texto === null) return
  const quantidade = Number(texto)
  if (!Number.isInteger(quantidade) || quantidade <= 0) {
    $('mensagem').innerHTML = alerta('erro', 'Informe uma quantidade inteira maior que zero.')
    return
  }
  try {
    const p = await api(`api/pecas/${id}/baixa`, { method: 'POST', body: { quantidade } })
    $('mensagem').innerHTML = alerta('ok', `Baixa de ${quantidade} em <b>${esc(p.codigo)}</b>: restam ${p.quantidade}.`)
    await Promise.all([carregarLista(), atualizarContagemBaixo()])
  } catch (erro) {
    $('mensagem').innerHTML = alerta('erro', textoErro(erro))
  }
}

// ---------------------------------------------------------------- editor
const form = $('form-peca')
const CAMPOS = ['codigo', 'nome', 'categoria', 'marca', 'precoCusto', 'precoVenda', 'quantidade', 'estoqueMinimo']

function limparErros() {
  form.querySelectorAll('.gg-campo').forEach((c) => {
    c.classList.remove('gg-invalido')
    c.querySelector('small').textContent = ''
  })
  $('erro-form').innerHTML = ''
}

async function abrirEditor(id) {
  limparErros()
  form.reset()
  editandoId = id
  $('compativeis').innerHTML = ''
  $('servicos-relacionados').innerHTML = ''
  $('editor-titulo').textContent = id ? 'Editar peça' : 'Nova peça'
  form.querySelectorAll('input').forEach((i) => (i.disabled = !podeGravar))
  $('salvar').hidden = !podeGravar
  $('editor').hidden = false
  $('editor').scrollIntoView({ behavior: 'smooth' })

  if (!id) return
  try {
    const p = await api(`api/pecas/${id}`)
    if (!podeGravar) $('editor-titulo').textContent = 'Peça'
    for (const c of CAMPOS) form.elements[c].value = p[c] ?? ''
    quantidadeCarregada = form.elements.quantidade.value
    $('compativeis').innerHTML = `
      <span class="gg-rotulo">Serve em ${p.veiculos.length} veículo(s)</span>
      <p class="gg-texto-suave">${p.veiculos.length
        ? p.veiculos.map((v) => esc(`${v.marca} ${v.modelo} (${v.anoInicio ?? '?'}–${v.anoFim ?? 'atual'})`)).join(' · ')
        : 'nenhum veículo cadastrado'}</p>`
    carregarServicosRelacionados(p) // sem await: a tela não espera o outro módulo
  } catch (erro) {
    $('erro-form').innerHTML = alerta('erro', textoErro(erro))
  }
}

// ---------------------------------------------------------------- integração (INTEGRACAO.md)
// Serviços de mão de obra que usam a peça, vindos do módulo Serviços. A API do Peças
// sempre responde 200: se o Serviços estiver fora, vem "aviso" e a tela segue normal.
async function carregarServicosRelacionados(peca) {
  const el = $('servicos-relacionados')
  el.innerHTML = `<span class="gg-rotulo">Serviços relacionados</span><p class="gg-carregando">buscando no módulo Serviços...</p>`

  // categoria primeiro ("Freios" acha "Troca de pastilhas de freio"); se não achar nada,
  // a 1ª palavra do nome ("Filtros" não casa, mas "Filtro" acha "Troca de óleo e filtro")
  const termos = [peca.categoria, peca.nome?.split(/\s+/)[0]].filter(Boolean)
  let r = { itens: [], aviso: null }
  try {
    for (const termo of termos) {
      r = await api(`api/integracao/servicos?busca=${encodeURIComponent(termo)}`)
      if (r.aviso || r.itens.length) break
    }
  } catch (erro) {
    r = { itens: [], aviso: textoErro(erro) }
  }
  if (editandoId !== peca.id) return // trocou de peça ou fechou o editor no meio

  const corpo = r.aviso
    ? `<div class="gg-alerta">${esc(r.aviso)}</div>` // a API já manda "Serviços indisponível — ..."
    : r.itens.length
      ? `<p class="gg-texto-suave">${r.itens
          .slice(0, 5)
          .map((s) => `${esc(s.nome)} · ${dinheiro.format(s.valor)}${s.tempoEstimadoMin ? ` · ~${s.tempoEstimadoMin} min` : ''}`)
          .join('<br>')}</p>`
      : `<p class="gg-texto-suave">nenhum serviço encontrado</p>`
  el.innerHTML = `<span class="gg-rotulo">Serviços relacionados</span>${corpo}`
}

// Situação dos outros módulos (healthz de cada um, em paralelo, no backend)
async function carregarModulos() {
  try {
    const modulos = await api('api/integracao/modulos')
    $('modulos').innerHTML =
      'Outros módulos: ' +
      modulos
        .map((m) => `<span class="gg-badge ${m.ok ? 'gg-badge-ok' : 'gg-badge-erro'}" title="${esc(m.aviso ?? 'no ar')}">${esc(m.modulo)}</span>`)
        .join(' ')
    $('modulos').hidden = false
  } catch {
    $('modulos').hidden = true // nunca quebra a tela
  }
}

function fecharEditor() {
  $('editor').hidden = true
  editandoId = null
}

async function salvar(evento) {
  evento.preventDefault()
  limparErros()
  const numero = (nome) => (form.elements[nome].value === '' ? null : Number(form.elements[nome].value))
  const corpo = {
    codigo: form.elements.codigo.value,
    nome: form.elements.nome.value,
    categoria: form.elements.categoria.value,
    marca: form.elements.marca.value,
    precoCusto: numero('precoCusto'),
    precoVenda: numero('precoVenda'),
    quantidade: numero('quantidade'),
    estoqueMinimo: numero('estoqueMinimo'),
  }
  // Editando sem mexer na quantidade: não envia (a API mantém a atual). Se o Orçamentos
  // deu baixa enquanto o formulário estava aberto, a baixa não é desfeita.
  if (editandoId && form.elements.quantidade.value === quantidadeCarregada) corpo.quantidade = null

  $('salvar').disabled = true
  try {
    const p = editandoId
      ? await api(`api/pecas/${editandoId}`, { method: 'PUT', body: corpo })
      : await api('api/pecas', { method: 'POST', body: corpo })
    fecharEditor()
    $('mensagem').innerHTML = alerta('ok', `Peça <b>${esc(p.codigo)}</b> salva.`)
    await Promise.all([carregarLista(), atualizarContagemBaixo()])
  } catch (erro) {
    // 400: erros por campo (ValidationProblem) · 409: código duplicado
    for (const [campo, msgs] of Object.entries(erro.dados?.errors ?? {})) {
      const el = form.querySelector(`[data-campo="${campo}"]`)
      if (!el) continue
      el.classList.add('gg-invalido')
      el.querySelector('small').textContent = msgs.join(', ')
    }
    $('erro-form').innerHTML = alerta('erro', textoErro(erro))
  } finally {
    $('salvar').disabled = false
  }
}

// ---------------------------------------------------------------- eventos
let espera
$('busca').addEventListener('input', () => {
  clearTimeout(espera)
  espera = setTimeout(recarregarDoInicio, 300)
})
$('filtros').addEventListener('submit', (e) => e.preventDefault())
for (const id of ['veiculo', 'categoria', 'so-baixo']) $(id).addEventListener('change', recarregarDoInicio)

$('anterior').addEventListener('click', () => { estado.pagina--; carregarLista() })
$('proxima').addEventListener('click', () => { estado.pagina++; carregarLista() })

$('linhas').addEventListener('click', (e) => {
  const botao = e.target.closest('button')
  if (!botao) return
  $('mensagem').innerHTML = ''
  if (botao.dataset.editar) abrirEditor(Number(botao.dataset.editar))
  if (botao.dataset.baixa) darBaixa(Number(botao.dataset.baixa))
})
$('nova').addEventListener('click', () => abrirEditor(null))
$('cancelar').addEventListener('click', fecharEditor)
form.addEventListener('submit', salvar)

// ---------------------------------------------------------------- início
try {
  await carregarFiltros()
} catch (erro) {
  $('mensagem').innerHTML = alerta('erro', `Erro ao carregar os filtros: ${textoErro(erro)}`)
}
carregarLista()
atualizarContagemBaixo().catch(() => {})
carregarModulos()
