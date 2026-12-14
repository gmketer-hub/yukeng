# Pacote visual do mundo

## Como aplicar

1. Menu **SimLife → Visual → Aplicar pacote visual (iluminacao + ssao + volume)**.
2. Salve a cena (Ctrl+S) se o Unity pedir.
3. Aperte Play.

O menu mexe em:

| Onde | O que fica |
|---|---|
| `Settings/RP/URP-SimLife.asset` | HDR, MSAA 4x, depth texture, sombras 4 cascatas 2048px a 160m, color grading HDR |
| `Settings/RP/URP-SimLife_Renderer.asset` | renderer feature **Screen Space Ambient Occlusion** |
| `Settings/RP/SimLifeVolume.asset` | Tonemapping ACES, Bloom, Color Adjustments, Vignette |
| `Settings/RP/SimLifeSky.mat` | ceu procedural (sol, atmosfera, exposicao) |
| Cena | ambient triluz, fog, luz direcional, camera (HDR/MSAA/depth/pós) e objeto **Global Volume** |

Tudo continua ajustavel no Inspector: o SSAO esta dentro do asset do renderer, nao no Volume
(esta versao do URP 17.6 so expoe o volume de SSAO com define `MODERN_SSAO`, que o pacote nao liga).

## Texturas reais (o que tira o cara de Minecraft)

Os slots ficam em `Assets/_Project/Settings/WorldConfig.asset`, secao **Atlas**. Deixando
`baseMap` vazio o mundo usa o atlas procedural de 256px que ja esta ai.

Spec do atlas:

- **16x16 tiles** no mesmo layout de `BlockTiles` (leitura da esquerda para direita, linha por linha):

  | # | Tile | # | Tile |
  |---|---|---|---|
  | 0 | topo de grama | 8 | topo de tronco |
  | 1 | lateral de grama | 9 | folhagem |
  | 2 | terra | 10 | minerio de carvao |
  | 3 | pedra | 11 | minerio de ferro |
  | 4 | pedregulho | 12 | agua |
  | 5 | areia | 13 | neve |
  | 6 | cascalho | 14 | argila |
  | 7 | lateral de tronco | 15 | Rocha matriz |

- **128 ou 256 px por tile** (atlas final 2048x2048 ou 4096x4096, potencia de dois).
- Cada tile **seamless** nas 4 bordas, senao aparece emenda no meio da face.
- Albedo: Texture Type **Default**, **sRGB ligado**, Compression **BC7** (High Quality).
- Normais: Texture Type **Normal Map**, crunch desligado.
- Mask: R = metallic, A = smoothness, **sRGB desligado** (Linear).
- Oclusao: qualquer canal, usa o **verde**; opcional, o SSAO ja resolve a maior parte.

Pode baixar imagens avulsas e montar o atlas em qualquer editor de imagem, ou usar um atlas
pronto desde que respeite a ordem da tabela. Fontes gratuitas com licenca livre:
ambientCG, Poly Haven, cgbookcase.

**Trocar em Play funciona**: os UVs gravados nas malhas continuam valendo, entao da para ir
testando atlas sem regenerar o mundo. Se os tiles ficarem com sangramento do vizinho ao longe,
baixe `Smoothness`/mips no import da textura.

## Ajustes rapidos depois de aplicar

- Mundo escuro/estourado: `SimLifeVolume` → Color Adjustments → **Post Exposure**.
- AO fraco ou manchado: renderer asset → SSAO → **Intensity** (2.2) e **Radius** (0.05).
- Somas duras: `URP-SimLife.asset` → **Shadow Distance** / Soft Shadows.
- Nevoe perto demais: `Window → Rendering → Lighting` → Fog Density (0.0022).
