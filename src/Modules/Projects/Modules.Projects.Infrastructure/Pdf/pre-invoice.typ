// Plantilla Typst de la prefactura de un cobro de proyecto. Viaja entera a `qcode-pdf` en cada request: el servicio es genérico y
// no guarda plantillas. Los datos llegan aparte, en el JSON de entrada: la serialización de `ProjectPreInvoicePdfDocument` en
// camelCase. Montos, horas y fechas llegan ya formateados: aquí no se calcula nada.
//
// Todo texto que llega en los datos se imprime como texto, nunca como marcado: un `#` o un `[` en el concepto o en el título de una
// historia sale tal cual. Por eso los datos entran sólo por `#valor`.
//
// Orden: encabezado con la empresa y el número, aviso si ya no es válida, bloque del cliente, concepto, tabla de líneas, totales y la
// cuenta a la que se transfiere.
#let data = json(sys.inputs.data)

#let tinta = rgb("#14181F")
// 5.8:1 sobre blanco: a 7pt un gris más claro deja de leerse.
#let apagado = rgb("#5F6672")
#let filete = rgb("#E3E5E9")
// Translúcido: los bloques no deben tapar la marca de agua, que va en el fondo de la hoja.
#let panel = tinta.transparentize(96%)
#let alerta = rgb("#9B1C1C")

// Liberation Sans la instala la imagen de `qcode-pdf`; la lista de respaldo evita que, sin ella, el documento salga en la serif por
// defecto sin que nadie se entere (mismo criterio que la plantilla de cotizaciones).
#set text(
  font: ("Liberation Sans", "Arial", "Helvetica"),
  size: 9pt,
  fill: tinta,
  lang: "es",
  number-width: "tabular",
)
#set par(leading: 0.62em, spacing: 0.62em)

#let rotulo(texto) = text(size: 7pt, weight: "bold", fill: apagado, tracking: 0.08em)[#upper(texto)]

// El pie y la marca de agua salen en cada hoja: un PDF se imprime y se separa.
#set page(
  paper: "a4",
  margin: (x: 16mm, top: 16mm, bottom: 18mm),
  background: if data.watermark != none {
    rotate(-40deg, text(size: 68pt, weight: "bold", fill: alerta.transparentize(86%))[#data.watermark])
  },
  footer: context [
    #line(length: 100%, stroke: 0.4pt + filete)
    #v(4pt)
    #grid(
      columns: (1fr, auto),
      text(size: 7pt, fill: apagado)[Prefactura #data.number · Sin valor fiscal],
      text(size: 7pt, fill: apagado)[Página #counter(page).display() de #counter(page).final().first()],
    )
  ],
)

// ---------------------------------------------------------------------------- encabezado

#grid(
  columns: (1fr, auto),
  column-gutter: 10mm,
  align: (left + top, right + top),
  [
    // Acotado por alto y por ancho: el archivo lo sube la empresa y su relación de aspecto es desconocida.
    #if data.logo != none [
      #image("assets/" + data.logo.fileName, width: 34mm, height: 16mm, fit: "contain")
      #v(5pt, weak: true)
    ]
    #text(size: 13pt, weight: "bold")[#data.companyName]
    #if data.companyIdentification != "" [
      #linebreak()
      #text(fill: apagado)[#data.companyIdentification]
    ]
  ],
  [
    #text(size: 15pt, weight: "bold")[Prefactura]
    #v(3pt, weak: true)
    #text(size: 11pt)[#data.number]
    #v(5pt, weak: true)
    #text(size: 8pt, weight: "bold", fill: alerta)[Documento sin valor fiscal]
    #v(6pt, weak: true)
    #grid(
      columns: (auto, auto),
      column-gutter: 6pt,
      row-gutter: 4pt,
      align: (right, left),
      rotulo("Fecha"), [#data.issuedOn],
      rotulo("Estado"), [#data.statusLabel],
      rotulo("Moneda"), [#data.currency],
    )
  ],
)

#if data.notice != none [
  #v(8pt)
  #block(width: 100%, inset: 8pt, radius: 2pt, stroke: 1pt + alerta)[
    #text(size: 10pt, weight: "bold", fill: alerta)[#data.notice]
  ]
]

#v(10pt)
#line(length: 100%, stroke: 0.6pt + filete)
#v(8pt)

// ---------------------------------------------------------------------------- cliente y concepto

#block(fill: panel, inset: 8pt, radius: 2pt, width: 100%)[
  #rotulo("Cliente")
  #v(3pt, weak: true)
  #text(weight: "bold")[#data.customerName]
  #if data.customerIdentification != "" [
    #linebreak()
    #text(fill: apagado)[#data.customerIdentification]
  ]
]

#v(8pt)
#grid(
  columns: (auto, 1fr),
  column-gutter: 8pt,
  row-gutter: 5pt,
  rotulo("Proyecto"), [#data.projectName],
  rotulo("Concepto"), [#data.concept],
  ..if data.period != none { (rotulo("Período"), [#data.period]) } else { () },
)

#v(10pt)

// ---------------------------------------------------------------------------- líneas

// Con horas, una fila por hora registrada; en un hito o en el soporte, sólo el concepto y su valor. El encabezado se repite en cada
// hoja (`table.header`).
#let titulos = if data.showsHours {
  ("Fecha", "Descripción", "Rol", "Horas", "IVA", "Valor")
} else {
  ("Descripción", "Valor")
}
#let anchos = if data.showsHours { (auto, 1fr, auto, auto, auto, auto) } else { (1fr, auto) }
// Desde qué columna van a la derecha las cifras.
#let cifras = if data.showsHours { 3 } else { 1 }

#table(
  columns: anchos,
  stroke: (x, y) => if y == 0 { none } else { (bottom: 0.4pt + filete) },
  fill: (x, y) => if y == 0 { tinta } else { none },
  inset: (x: 5pt, y: 5pt),
  align: (x, y) => if x >= cifras { right + horizon } else { left + horizon },
  table.header(..titulos.map(titulo => text(fill: white, weight: "bold")[#titulo])),
  ..data.lines.map(fila => if data.showsHours {
    ([#fila.date], [#fila.description], [#fila.role], [#fila.hours], [#fila.taxRate], [#fila.value])
  } else {
    ([#fila.description], [#fila.value])
  }).flatten(),
)

// ---------------------------------------------------------------------------- totales

#let totales = data.totals
// Una fila opcional: lo que llega nulo no se imprime.
#let fila(nombre, valor) = if valor != none { (rotulo(nombre), [#valor]) } else { () }

#v(8pt)
#block(breakable: false, width: 100%)[
  #align(right)[
    #grid(
      columns: (auto, auto),
      column-gutter: 14pt,
      row-gutter: 5pt,
      align: (right, right),
      ..fila("Horas trabajadas", totales.gross),
      ..fila("Anticipo descontado", totales.advance),
      ..fila("De la base gravada", totales.advanceTaxable),
      ..fila("De la base exenta", totales.advanceExempt),
      ..fila("Subtotal", totales.subtotal),
      ..fila("Base gravada", totales.taxableBase),
      ..fila("Base exenta", totales.exemptBase),
      ..totales.taxes.map(impuesto => fila(impuesto.label, impuesto.amount)).flatten(),
      rotulo("Total"), text(size: 11pt, weight: "bold")[#totales.total],
    )
  ]
]

// ---------------------------------------------------------------------------- cuenta

// Sin cuenta el bloque no sale.
#if data.account != none [
  #v(14pt)
  #block(breakable: false, fill: panel, inset: 8pt, radius: 2pt, width: 100%)[
    #rotulo("Transfiere a")
    #v(4pt, weak: true)
    #text(weight: "bold")[#data.companyName]
    #v(4pt, weak: true)
    #grid(
      columns: (auto, 1fr),
      column-gutter: 8pt,
      row-gutter: 4pt,
      rotulo("Banco"), [#data.account.bankName],
      rotulo("Cuenta"), [#data.account.accountNumber],
      rotulo("Moneda"), [#data.account.currency],
    )
  ]
]
