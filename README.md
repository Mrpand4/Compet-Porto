# Simulador Competitividade - Porto Imetame

Aplicacao em C# (ASP.NET Core) para simulacao competitiva de cargas entre `IMETAME`, `SANTOS` e `RIO`.

## O que mudou

- A aplicacao agora usa `SQLite` como fonte principal de dados.
- A planilha `Data/Simulador.xlsx` e usada apenas para carga inicial (bootstrap) quando o banco ainda nao existe.
- Foi criada a aba `Configuracoes` para editar parametros de calculo sem depender do Excel.
- Existem duas tabelas persistidas no banco:
  - `cities`: base de cidades (UF, zona, municipio, distancias, cargas).
  - `city_calculations`: resultados calculados (custos, vencedor, diferenca, raios).
- Ao salvar configuracoes, os calculos sao recalculados e gravados novamente no SQLite.

## Funcionalidades

- Mapa por `Estados` e `Municipios`.
- Corredores de municipios sem carga para todos os portos (`IMETAME`, `SANTOS`, `RIO`).
- Zoom in/out/reset no mapa.
- Detalhes no hover/clique (vencedor, diferenca para Imetame e containers).
- Resumo por UF com `Carga EXP`, `Carga IMP` e `Carga Total`.
- Tabela de calculos por municipio com filtros por coluna.
- Relatorio de impressao com mapa municipal, metricas, regra de desconto e resumo por UF.

## Executar

```bash
dotnet run
```

Abra no navegador a URL exibida pelo `dotnet run`.

## Parametros por URL

- `/?visao=municipio` para abrir direto na visao municipal.
- `/?aba=config` para abrir direto na aba de configuracoes.
- `/?modo=p&valor=1.05` ou `/?modo=f&valor=200` para sobrescrever regra/valor em uso.
- `/?arquivo=C:\caminho\arquivo.xlsx` para definir a planilha de bootstrap quando necessario.

## API JSON

Endpoint:

`/api/simulacao`

Aceita `modo`, `valor` e `arquivo` via query string.

## Arquivos de dados padrao

- Banco SQLite: `Data/competitividade.db`
- Planilha de bootstrap: `Data/Simulador.xlsx`
- Mapa (GeoJSON): `Data/brazil-states.geojson`
- Municipios (GeoJSON por UF): `Data/municipios/*.min.json`
