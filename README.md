# OSU DA SHOPEE

Jogo de ritmo desktop standalone para Windows inspirado em **osu!standard**, desenvolvido em **C# (.NET 9)** com renderização 2D acelerada por hardware em **Full HD (1920×1080)**, áudio de baixíssima latência e **gerador procedural de beatmaps (DSP v4)** que transforma qualquer arquivo `.mp3` local em **8 dificuldades jogáveis (de ~2★ até ~9★)**.

## Download Direto (Windows 10/11 64-bit — Não precisa instalar nada!)

Baixe o executável único pronto para jogar na página de Releases:

- **Download direto (`OsuDaShopee.exe` — v1.1.0):** https://github.com/Shulops/osu-da-shopee/releases/latest/download/OsuDaShopee.exe
- **Todas as versões / Releases:** https://github.com/Shulops/osu-da-shopee/releases

> **Dica:** por ser um executável independente sem assinatura digital, na primeira vez o Windows SmartScreen pode exibir um aviso — basta clicar em **Mais informações → Executar assim mesmo**.

## Principais Recursos

- **Acelerador de Velocidade até 4.00x (Rate / Speed Mod):**
  - Acelere (ou desacelere) **qualquer mapa** — `.mp3` gerado, mapa oficial `.osz` ou Demo — de **`0.50x` até `4.00x`** com atalhos rápidos **`1x` · `1.5x` · `2x` · `3x` · `4x`** direto no menu (ou slider fino nas Configurações).
  - Atualiza em tempo real o áudio do preview, BPM, duração, Star Rating efetivo e concede bônus de pontuação em velocidades acima de `1.00x`.

- **Gerador Automático de Beatmaps a partir de `.mp3` (DSP v4):**
  - Análise espectral offline (STFT + separação harmônico-percussiva HPSS), detecção de BPM/offset e foco em ataques vocais, melódicos e percussivos reais.
  - Gera **8 dificuldades calibradas de ~2★ até ~9★** em toda música importada: `Easy`, `Normal`, `Hard`, `Insane`, `Expert`, `Extra`, `Master` e `Godmode`.
  - **Favoritar Geração de Mapa:** gostou de um layout gerado? Clique em **`★ Favoritar`** para salvar um snapshot completo daquela geração, teste novos layouts à vontade com **`Novo Layout`** e volte instantaneamente clicando em **`← Voltar Favorito`**.
- **Suporte nativo a mapas e skins do osu!:**
  - Importe pacotes oficiais **`.osz`** / **`.osu`** (incluindo áudio `.mp3` e `.ogg` Vorbis, capa e múltiplas dificuldades).
  - Importe skins nativas do osu! no formato **`.osk`** ou pastas extraídas com **`skin.ini`** (elementos visuais, cursor, números, hitsounds e combo colors).
- **Navegador de Arquivos Integrado no Jogo (zero Alt+Tab):**
  - Clique em **`+ Importar Arquivos`** (ou arraste `.mp3`, `.osz`, `.osu` ou `.osk` direto na janela) para importar sem sair da tela cheia.
- **Gameplay fiel ao osu!standard:**
  - Hit Circles com Approach Circles (AR), Sliders curvos (Bézier/Catmull-Rom) com ticks e setas de retorno, Spinners de tela cheia, janelas de precisão OD (`300`, `100`, `50`, `Miss`), sistema de HP, notas `SS / S / A / B / C / D` e barra de erro de timing.
  - Entrada dupla configurável (teclado `Z` / `X` + mouse com Raw Input, sensibilidade ajustável de `0.4x` a `3.0x` e opção para desativar cliques do mouse durante a partida).
  - 4 temas visuais com troca em tempo real: **Neon Glass**, **Frutiger Aero**, **Monochrome Dark** e **Monochrome Light**.

## Requisitos

- Windows 10 ou Windows 11 (64-bit)
- [.NET 9 SDK](https://dotnet.microsoft.com/download/dotnet/9.0) (para compilar e rodar a partir do código-fonte)

## Como Compilar e Jogar

```powershell
# Clonar o repositório
git clone https://github.com/Shulops/osu-da-shopee.git
cd osu-da-shopee

# Compilar em Release
dotnet build OsuDaShopee.sln -c Release

# Executar o jogo
dotnet run --project src/OsuDaShopee.Game/OsuDaShopee.Game.csproj -c Release
```

O executável compilado também fica em:
`src\OsuDaShopee.Game\bin\Release\net9.0-windows7.0\OsuDaShopee.Game.exe`

## Controles Padrão

| Ação | Tecla / Controle |
| --- | --- |
| Clicar notas | `Z` / `X` (remapeável) ou botões do mouse |
| Navegar músicas / dificuldades | `↑` / `↓` e `←` / `→` (ou scroll do mouse) |
| Iniciar música selecionada | `Enter` ou botão **`JOGAR`** |
| Abrir Configurações | `Ctrl + O` |
| Buscar na biblioteca | `Ctrl + F` |
| Alternar Tela Cheia / Janela | `F11` ou `Alt + Enter` |
| Pausar / Reiniciar rápido | `Esc` / `` ` `` |

## Estrutura do Projeto

- `src/OsuDaShopee.Core` — Modelos de beatmap, regras de gameplay (OD/AR/CS/HP/Score), parser `.osu`, gerador procedural DSP v4 (`SpectralAnalyzer`, `TempoDetector`, `OnsetSelector`, `FlowPlacer`, `StarRatingCalculator`), skins e persistência (`LibraryStore`).
- `src/OsuDaShopee.Audio` — Engine WASAPI/NAudio de baixa latência, relógio sub-milissegundo, decodificador MP3/OGG (`NVorbis`) e importador `.osz`.
- `src/OsuDaShopee.Game` — Renderização GPU em Raylib-cs, shaders GLSL, fontes 2× HiDPI, telas, overlays e navegador de arquivos integrado.
- `tests/` — Suíte automatizada com **98 testes unitários** (Core, Audio e Game).

## Executar Testes

```powershell
dotnet test OsuDaShopee.sln -c Release
dotnet run --project src/OsuDaShopee.Game/OsuDaShopee.Game.csproj -c Release -- --smoke-test
```
