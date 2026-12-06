#import "@preview/tiaoma:0.3.0": barcode
#set page(width: 100mm, height: 60mm, margin: 4mm)
#set text(font: "Liberation Sans")
#set par(spacing: 1.5mm, leading: 0.3em)
#set block(spacing: 1.5mm)
#let d = json(sys.inputs.data)
#for item in d.labels [
  #block(height: 100%, width: 100%, clip: true)[
    #align(center)[#text(size: 8pt)[#if item.at("kind", default: none) != none [#item.kind] else [Placa]]]
    #align(center)[#barcode(item.code, "Code128", width: 80mm, height: 22mm)]
    #align(center)[#text(size: 12pt, weight: "bold")[#item.code]]
    #if item.orderNumber != none [
      #align(center)[#text(size: 10pt)[Pedido #item.orderNumber]]
    ]
    #if item.customerName != none [
      #align(center)[#text(size: 8pt)[#item.customerName]]
    ]
    #if item.at("purchaseOrderNumber", default: none) != none [
      #align(center)[#text(size: 10pt)[Orden de compra #item.purchaseOrderNumber]]
    ]
    #if item.at("supplierName", default: none) != none [
      #align(center)[#text(size: 8pt)[#item.supplierName]]
    ]
  ]
  #pagebreak(weak: true)
]
