# Design Document — Standalone osu!standard Rhythm Game com Gerador Procedural de Beatmaps (.mp3)

**Data:** 2026-12-10  
**Workspace:** `e:\OSU DA SHOPEE`  
**Escopo:** Projeto completo (aplicação desktop Windows standalone em C# / .NET 9)

---

## 1. Intenção e Motivação

Construir um jogo rítmico desktop standalone para Windows que replica fielmente a jogabilidade, responsividade e sensação do **osu!standard**, tendo como diferencial central um **gerador automático offline de beatmaps a partir de qualquer `.mp3` local**.

- **Motivação principal:** Permitir que o jogador escolha qualquer `.mp3` do computador, solte no jogo e já tenha 3 dificuldades jogáveis (Easy, Normal e Hard) prontas em poucos segundos — sem depender de baixar mapas prontos.
- **Uso:** Estritamente não comercial; experimento para testar na prática o limite de qualidade técnica, visual e de jogabilidade de um software complexo criado por IA.
- **O que define sucesso:**
  1. Jogar um `.mp3` qualquer gera mapas genuinamente sincronizados à batida e com fluxo agradável de cursor (não círculos aleatórios fora de ritmo).
  2. Latência áudio-visual imperceptível, input responsivo em monitores 144Hz+ e hitsounds instantâneos.
  3. Visual moderno, limpo e vibrante (estilo osu!lazer com estética dark neon/glassmorphism), rodando com `dotnet run` sem downloads manuais de DLLs ou assets faltando.

### Objetivos (Goals)
- Suporte completo às 3 mecânicas do osu!standard: **Hit Circles** (com Approach Circles e combo), **Sliders** (curvas Bezier/Catmull-Rom, slider ball, follow circle, ticks e repeat arrows) e **Spinners**.
- Sistema fiel de parâmetros (**AR, CS, OD, HP**), pontuação, combo, precisão %, barra de erro de timing e notas finais (**SS, S, A, B, C, D**).
- Input duplo de baixa latência (**Mouse L/R + Teclado configurável `Z`/`X`**), bloqueio opcional dos botões do mouse durante gameplay, sensibilidade customizável (`0.4x–3.0x`) via raw mouse input e cursor com trilha suave.
- Pipeline offline em C# puro que analisa qualquer `.mp3` em ~1–2 segundos (BPM, offset, separação harmônico-percussiva HPSS, onsets multi-banda, 3 dificuldades e algoritmo ergonômico de fluxo + estimativa de Star Rating).
- Experiência completa de UI moderna: **Song Select** (drag-and-drop + file picker, biblioteca persistente, capa do álbum extraída do ID3, preview no refrão com waveform, 3 cards de dificuldade), **Gameplay HUD**, **Pause/Fail**, **Settings Overlay** em tempo real e **Results Screen**.

### Não-Objetivos (Non-Goals)
- Multiplayer online, leaderboards na nuvem ou conta de usuário.
- Editor manual de beatmaps ou importador/exportador de pacotes `.osz`/`.osu` (decisão inicial: biblioteca própria em JSON; exportação pode entrar no futuro se desejada).
- Suporte cross-platform para Linux/macOS nesta versão (foco total em baixa latência no Windows x64).
- Mods competitivos do osu! (HR, DT, HD, FL) no escopo inicial (exceto um toggle opcional de No-Fail para testes casuais, desligado por padrão).

### Anti-Objetivos (O que caracterizaria fracasso mesmo compilando)
- Dessincronia perceptível entre música e círculos (> 10 ms de drift) ou hitsounds atrasados.
- Sliders com emendas visuais feias de sobreposição alfa em curvas fechadas.
- Mapas gerados com teleportes impossíveis de tela a tela, notas cortadas nas bordas ou spam aleatório desconectado do ritmo.
- Visual "arte de programador" (retângulos chapados sem animação, fonte padrão pixelada) ou necessidade de baixar `.dll`/`.wav` externos manualmente para o jogo abrir.

---

## 2. Abordagens Consideradas e Escolha

Foram avaliadas 3 arquiteturas viáveis para Windows + C# (.NET 8/9):

| Abordagem | Resumo Técnico | Prós | Contras / Trade-offs |
|---|---|---|---|
| **1. `Raylib-cs` + `NAudio` (WASAPI) + DSP em C# (`NWaves` + HPSS)** *(Escolhida)* | Raylib-cs 8.x (OpenGL/GLFW, `raylib.dll` no NuGet) para render 2D/shaders/drag-and-drop/raw mouse + NAudio 3.x (`WasapiPlayer`/`WasapiOut` EventSync) para áudio unificado e decode MP3 + DSP STFT/HPSS puro em C#. | 100% NuGet (`dotnet run` direto, zero DLL manual); shaders GLSL direto de strings (`LoadShaderFromMemory`) sem content pipeline; drag-and-drop nativo e raw mouse motion integrados; controle total sobre cada ms do clock e da UI moderna. | Camada de UI (cards, sliders, overlay) é construída sob medida em vez de vir de um framework pronto — o que, para estética moderna animada, é vantajoso. |
| **2. `ppy.osu.Framework` (engine do osu!lazer + BASS)** | Usa a própria engine do osu!lazer via NuGet (já empacota BASS nativo, `SmoothPath`, relógio `TrackBass`, cena e UI). | Fidelidade nativa imediata ao osu!lazer e infraestrutura pronta. | Framework enorme, muito opinativo e com quebras frequentes de API entre releases mensais; alto atrito técnico para desenvolvimento autônomo e menor clareza arquitetural. |
| **3. `MonoGame (DesktopGL)` + `ManagedBass` (ou `NAudio`)** | Engine 2D clássica (`SpriteBatch` + `RenderTarget2D`) combinada com BASS ou NAudio. | Base 2D madura e estável. | `ManagedBass` exige download manual da `bass.dll` fora do NuGet; shaders exigem Content Pipeline (`MGCB`); drag-and-drop e raw input pedem wrappers Win32 adicionais. |

**Decisão confirmada pelo usuário:** **Abordagem 1 (`Raylib-cs` + `NAudio` WASAPI + DSP puro em C#)**.  
**Análise de áudio:** DSP avançado em C# puro (STFT + Separação Harmônico-Percussiva HPSS) em vez de modelos ML/ONNX pesados — mantendo geração em ~1–2s offline na CPU e pacote leve/autocontido.

### Restrições Técnicas e Decisões do Arquiteto (Marcadas como Proposta)
- **Target Framework:** `net9.0` (compatível com o pedido `.NET 8 ou .NET 9`, já com runtime 9.0 instalado na máquina, e habilita `NAudio 3.x` com `WasapiPlayer` de latência mínima + `Raylib-cs 8.x`). *(Decisão técnica proposta)*
- **Pacotes NuGet:** `Raylib-cs` (8.x), `NAudio` (3.x), `NWaves` (0.9.6), `TagLibSharp` (2.3.0), `xUnit` (para testes do core). Zero binários externos fora do NuGet. *(Decisão técnica proposta)*
- **Assets autocontidos:**
  - **Hitsounds:** sintetizados proceduralmente em memória na inicialização (timbre limpo inspirado nos hitsounds clássicos do osu!: normal, whistle, finish, clap, slidertick, sliderslide, spinnerbonus, combobreak, cliques de UI), com suporte opcional a override colocando `.wav` em `assets/skin/`. *(Decisão técnica proposta)*
  - **Fontes e Unicode/CJK:** cadeia de fallback com fontes do Windows (`Segoe UI` → `Yu Gothic UI` → `Malgun Gothic` → `Microsoft YaHei` + símbolos de UI como `★`) com rasterização sob demanda em atlas dinâmico na GPU, garantindo que títulos/artistas em Português, Inglês, Japonês, Coreano e Chinês renderizem com nitidez (sem `□□□`). *(Confirmado pelo usuário; biblioteca de rasterização a critério da implementação)*
  - **Background das músicas:** extração automática da capa embutida (tag ID3 `APIC`) com blur por shader GLSL + dim configurável; quando o `.mp3` não tiver capa, shader procedural animado com gradiente neon reativo ao áudio. *(Decisão técnica proposta)*
- **Persistência local:** Biblioteca salva em `./Library/<songId>/` relativa ao executável, **copiando o `.mp3` importado** para dentro da pasta da música (evitando quebra caso o arquivo original seja movido) junto de metadados, capa extraída, waveform resumido, os 3 beatmaps gerados em JSON e melhores pontuações locais. Botão **"Regerar"** permite gerar uma nova seed de posicionamento sem reanalisar o espectro inteiro. *(Decisão técnica proposta)*
- **File Picker nativo:** P/Invoke direto em `comdlg32.dll` (`GetOpenFileNameW`) para o botão "Importar MP3", evitando dependência pesada de WinForms/WPF. *(Decisão técnica proposta)*

---

## 3. Mecânicas de Gameplay (osu!standard)

### 3.1 Sistema de Coordenadas (Playfield Canônico)
- O campo de jogo lógico usa o espaço clássico **512 × 384 osu!px** (proporção 4:3), centralizado dinamicamente em qualquer janela/resolução (1080p, 1440p, ultrawide, janela redimensionável ou borderless fullscreen) com margem externa confortável (~85% da altura da tela).
- Conversão bidirecional `PlayfieldToScreen(Vector2)` e `ScreenToPlayfield(Vector2)` centralizada em `PlayfieldTransform`.
- Área segura para posicionamento procedural: `x ∈ [48, 464]`, `y ∈ [48, 336]` (ajustada dinamicamente pelo raio do círculo para nunca cortar na borda).

### 3.2 Fórmulas de Dificuldade (AR, CS, OD, HP)
- **Circle Size (CS):**
  $$r_{\text{osu}} = 54.4 - 4.48 \times \text{CS}$$
- **Approach Rate (AR):**
  - Preempt (tempo que o objeto aparece antes do hit):
    $$\text{preemptMs} = \begin{cases} 1800 - 120 \cdot \text{AR}, & \text{AR} < 5 \\ 1200 - 150 \cdot (\text{AR} - 5), & \text{AR} \ge 5 \end{cases}$$
  - Fade-in:
    $$\text{fadeInMs} = \begin{cases} 1200 - 80 \cdot \text{AR}, & \text{AR} < 5 \\ 800 - 100 \cdot (\text{AR} - 5), & \text{AR} \ge 5 \end{cases}$$
  - Escala do Approach Circle: interpola linearmente de `3.5x` para `1.0x` ao longo de `preemptMs`.
- **Overall Difficulty (OD) — Janelas de Timing e Regras de Julgamento (Clássico Amigável — confirmado):**
  - **300:** $|\Delta t| \le 80 - 6 \cdot \text{OD}$ ms
  - **100:** $|\Delta t| \le 140 - 8 \cdot \text{OD}$ ms
  - **50:** $|\Delta t| \le 200 - 10 \cdot \text{OD}$ ms
  - **Notelock Espacial e Cliques Adiantados:** Um clique avalia apenas o objeto ativo mais antigo **sob o cursor** (`dist <= r_osu`) dentro da janela de interação `[-400 ms, +window50]`.
    - Se clicado cedo demais (`-400 ms <= Δt < -window50`), o objeto faz uma animação curta de **shake** (feedback tátil) sem registrar Miss punitivo.
    - Se passar de `+window50` sem ser acertado, registra **Miss**.
- **HP Drain & Recovery (Auto-Calibrado por Beatmap — decisão técnica):**
  - HP inicia em `100%` (`[0, 100]`).
  - Dreno passivo base `baseDrainPerSec = 1.6 + 0.55 * HP`, **pausado** durante lead-in, pausas (`breaks ≥ 2.0 s`), após o último objeto e durante **Spinners** (spinners apenas recuperam HP com giros).
  - **Auto-calibração por mapa (garantia de SS sobrevivível):** Ao finalizar a geração de um beatmap, `BeatmapGeneratorPipeline` simula uma run 100% SS sobre os objetos gerados e reduz proporcionalmente o multiplicador de dreno daquele mapa caso o HP mínimo caia abaixo de `25%` em versos calmos/lentos — garantindo que uma run perfeita nunca morra por baixa densidade da música.
  - Recuperação: 300 (`+6.0`), 100 (`+2.2`), 50 (`+0.5`), slider tick (`+1.5`), slider end (`+3.0`), spin extra (`+2.0`).
  - Penalidade: Miss (`-(6.5 + 1.1 * HP)`), Slider break (`-(3.5 + 0.6 * HP)`).
  - Ao atingir `0%`, entra na tela de **Fail** (a menos que o toggle opcional No-Fail esteja ativo).

### 3.3 Hit Objects
1. **Hit Circle:**
   - Exibe cor de combo + número sequencial (`1..N`), borda branca luminosa, preenchimento suave com gradiente radial e Approach Circle encolhendo.
   - Ao acertar: explode suavemente (scale-out + fade), toca o hitsound atribuído, exibe julgamento (`300`/`100`/`50`) e plota traço colorido na barra de Hit Error.
2. **Slider:**
   - Suporta curvas **Linear**, **Bezier** (grau 2/3/N via De Casteljau) e **Catmull-Rom** (splines suaves).
   - **Parametrização por comprimento de arco (Arc-Length LUT):** A curva é reamostrada em tabela uniforme de distâncias na carga do mapa para que a **Slider Ball** se mova em velocidade constante real (`sliderVelocity * baseVelocity`), sem acelerar/frear em pontos de controle.
   - **Mecânica de tracking e julgamento (estilo `osu!stable` clássico — confirmado):**
     - **Cabeça do slider:** aprovação binária dentro de `±window50` (`+30 pts`, `+1 combo`; errar quebra combo, mas a cabeça **não** gera denominador separado de Accuracy%).
     - Enquanto o tempo estiver entre `startTime` e `endTime`, se qualquer tecla/botão ativo estiver pressionado e o cursor estiver dentro do **Follow Circle** (`2.4x` raio quando ativo, `1.0x` raio para reengajar), o tracking fica ativo (o Follow Circle expande suavemente).
     - **Slider Ticks** espaçados a cada `beatLength / tickRate` (usando o `TimingPoint` local): se tracked no instante do tick → `+10 pts`, `+1 combo`, toca `slidertick`; se não → quebra combo (`combobreak`).
     - **Repeat Arrows** nas extremidades quando `repeats > 1`: invertem a direção da bola e dão `+30 pts`, `+1 combo` + hitsound de borda se tracked (ou quebra combo se não).
     - **Cauda do slider (leniency de 36 ms):** soltar ou sair até `36 ms` antes de `endTime` mantendo tracking até esse ponto ainda valida a cauda (`+30 pts`, `+1 combo`); perder apenas a cauda **não** quebra combo.
     - **Julgamento final único por Slider (entra na Accuracy%):** `100%` dos checkpoints (head + ticks + repeats + tail) → **300**; `≥ 50%` → **100**; `> 0` → **50**; `0` → **Miss**.
   - **Renderização sem artefatos de sobreposição (Crítico):**
     - Cada slider visível é pré-renderizado/renderizado em um `RenderTexture2D` dedicado (ou cacheado por slider ativo) usando shader de distância ao eixo central + teste de profundidade (`depth = normalizedDistanceFromSpine`): pixels mais próximos do centro vencem o depth test, produzindo uma borda externa uniforme e corpo translúcido perfeito mesmo quando a curva faz laços ou dobras fechadas. Depois a textura pronta é composta sobre o playfield com alfa translúcido (~`0.72`).
3. **Spinner:**
   - Anel neon centralizado em tela cheia com anel de progresso externo, indicador de RPM e texto de bônus.
   - Calcula variação angular acumulada $\Delta\theta = \text{wrap}(-\pi, \pi, \theta_t - \theta_{t-1})$ em torno do centro do playfield (aceita sentido horário e anti-horário; ignora ruído se cursor estiver a `< 8 px` do centro).
   - Rotações exigidas: `reqRotations = durationSec * (2.6 + 0.35 * OD)`.
   - Julgamento ao terminar: `≥ 100%` → **300** (+1000 pts por rotação extra + hitsound `spinnerbonus`), `≥ 75%` → **100**, `≥ 50%` → **50**, `< 50%` → **Miss**.

### 3.4 Pontuação, Precisão e Notas (Grades)
- **Score por objeto:** `base * (1 + (max(0, combo - 1) * diffMultiplier) / 25)` onde `base ∈ {300, 100, 50}` e `diffMultiplier` varia de `2` (Easy) a `4` (Hard), somado aos pontos fixos de slider ticks (`+10`), heads/repeats/tails (`+30`) e spins (`+100` / `+1000` bônus).
- **Accuracy (%):**
  $$\text{Acc} = \frac{300 \cdot n_{300} + 100 \cdot n_{100} + 50 \cdot n_{50}}{300 \cdot (n_{300} + n_{100} + n_{50} + n_{\text{miss}})} \times 100$$
- **Grades:**
  - **SS:** `Acc == 100%`
  - **S:** `ratio300 > 90%`, `ratio50 <= 1%`, `nMiss == 0`
  - **A:** (`ratio300 > 80%` e `nMiss == 0`) ou (`ratio300 > 90%`)
  - **B:** (`ratio300 > 70%` e `nMiss == 0`) ou (`ratio300 > 80%`)
  - **C:** `ratio300 > 60%`
  - **D:** Caso contrário.

---

## 4. Sistema de Input e Sensibilidade (Windows High-Refresh)

- **Canais de clique independentes (4 slots):** `Key1` (padrão `Z`), `Key2` (padrão `X`), `MouseLeft`, `MouseRight`.
  - Cada canal mantém estado `IsDown`, `JustPressed`, `JustReleased` e contador de cliques para o **Key Overlay** no canto direito.
  - Alternar entre `Z` e `X` (ou soltar `Z` mantendo `X` pressionado durante um slider) nunca interrompe o hold do slider porque o estado de hold é `AnyActiveInputDown`.
- **Bloqueio de cliques do mouse em gameplay:** Flag `DisableMouseButtonsInGameplay` (padrão `false`, alternável no Settings Overlay). Quando ativa, `MouseLeft` e `MouseRight` são ignorados para acertos/holds durante gameplay ativo, mas continuam funcionando normalmente em menus, Pause, Settings e Results.
- **Raw Mouse Input + Sensibilidade (`0.4x` a `3.0x`) + Toggle para Tablet (confirmado):**
  - Configuração **"Raw Input (Mouse)"** nas Settings (padrão **ligado**):
    - **Ligado (Mouse):** Durante gameplay ativo, chamamos `Raylib.DisableCursor()` (`GLFW_RAW_MOUSE_MOTION` no Windows, sem aceleração do SO), capturamos `delta = Raylib.GetMouseDelta()`, aplicamos `virtualCursor += delta * sensitivity`, limitamos à janela e renderizamos nosso cursor customizado. Ao pausar ou abrir menus, sincronizamos `Raylib.SetMousePosition(...)` e chamamos `Raylib.EnableCursor()` para transição sem salto.
    - **Desligado (Cursor Absoluto / Compatível com Tablet):** Mantém `Raylib.HideCursor()` e lê diretamente `Raylib.GetMousePosition()`, funcionando naturalmente com mesas digitalizadoras em modo absoluto (Wacom, Huion, OpenTabletDriver).
- **Cursor Trail:** Ring-buffer de 24 pontos com timestamp (`Position`, `TimestampSec`, `Scale`). O fade e o tamanho decaem em função do tempo (ex.: `110 ms` de vida útil), mantendo visual idêntico tanto em 60 FPS quanto em 144/240+ FPS.

---

## 5. Engine de Áudio e Sincronização Sub-Milissegundo

### 5.1 Arquitetura do Mixer Único (Zero-Lag)
- Uma única instância persistente de `NAudio` **`WasapiOut` / `WasapiPlayer`** em modo **Shared + EventSync** com buffer baixo (~`10–15 ms`), inicializada na taxa de amostragem nativa do dispositivo padrão do Windows (tipicamente `48000 Hz`, Stereo, `IEEE Float 32-bit`) para evitar resampling do mixer do SO.
- **Pré-decodificação da música ativa em RAM:** Ao selecionar/iniciar uma música, o `.mp3` é decodificado via `MediaFoundationReader` e convertido para o formato do mixer em um `float[]` na memória (~35–45 MB para uma música de 3.5 min em stereo 48kHz).
  - *Benefícios:* Zero I/O de disco ou jitter de decodificação MP3 durante o jogo, seek instantâneo para o preview do refrão no Song Select e Quick Retry em `< 5 ms`.
- **Custom Lock-Free `RhythmAudioMixer` (`ISampleProvider`):**
  - Roda no callback de alta prioridade da thread de áudio WASAPI, **zero alocações no heap** (sem `new`, sem LINQ).
  - Mixa simultaneamente:
    1. O buffer PCM da música (com controle atômico de estado Play/Pause/Seek e volume `Master * Music`).
    2. Um pool fixo de até **32 vozes de hitsound** pré-alocadas (`struct ActiveVoice { float[] Data; int Position; float Gain; }`), acionadas via fila lock-free (`ConcurrentQueue` ou ring-buffer atômico) diretamente da thread de gameplay.
    3. Soft limiter (`MathF.Tanh` leve apenas acima de `0.95f`) para evitar clipping em streams rápidos.

### 5.2 Relógio Sub-Milissegundo (`SyncClock`)
Em jogos rítmicos, `AudioFileReader.CurrentTime` tem atraso do tamanho do buffer, e `WasapiOut.GetPosition()` avança em degraus de ~10 ms. Por isso, implementamos um **relógio interpolado com PLL** (inspirado no `DecoupleableInterpolatingFramedClock` do osu!):

```text
[WASAPI Hardware Position] ──► musicTimeHardwareMs (+ GlobalAudioOffsetMs)
                                         │
                                  Drift Check (PLL)
                                         ▼
[Stopwatch / QPC Δt] ────────► CurrentTimeMs (suave a 144/240+ FPS, monotônico)
```

1. **Lead-in pré-música:** Antes de `t = 0 ms`, o relógio roda em tempo negativo (ex.: `-1800 ms → 0 ms`) puramente via `Stopwatch` para que círculos próximos ao início tenham Approach Circle completo; ao cruzar `0 ms`, dispara a música no mixer.
2. **Durante reprodução ativa:**
   - O `RhythmAudioMixer` mantém um contador atômico da amostra de música atualmente entregue ao buffer (`mixedMusicSampleIndex`) correlacionado ao deslocamento do relógio de hardware do WASAPI (`GetPosition()` menos o buffer ainda na fila de saída), permitindo pausar, dar seek ou trocar de faixa no mixer persistente sem perder referência temporal.
   - A cada frame, avançamos `interpolatedMs += qpcDeltaMs` e comparamos com `hardwareMs` (`+ GlobalAudioOffsetMs`).
   - Correção suave:
     - Se `|hardwareMs - interpolatedMs| <= 2.0 ms`: convergência ultrassuave (`+= error * 0.05`) — elimina jitter sem saltos visuais.
     - Se `2.0 ms < |error| <= 25.0 ms`: convergência rápida (`+= error * 0.25`).
     - Se `|error| > 25.0 ms` (ex.: após seek/unpause): snap direto para `hardwareMs`.
   - Durante gameplay normal, `CurrentTimeMs` nunca retrocede (garantia de monotonicidade para o motor de julgamento).

---

## 6. Algoritmo Procedural: MP3 → Beatmap (DSP Pipeline)

Todo o processamento roda offline em background thread (`Task.Run`) ao importar um `.mp3` (tempo alvo: **~1–2 segundos** para uma música de 3–4 min), exibindo progresso por etapa na UI.

### Etapa 1 — Decodificação, Metadados e Waveform
- `TagLibSharp` lê `Title`, `Artist`, `Album` e capa embutida (`Pictures[0]`). Se não houver tag, limpa o nome do arquivo.
- `NAudio` (`MediaFoundationReader`) decodifica para:
  - Mono `44100 Hz` `float[]` para o pipeline DSP.
  - Resumo visual de 240 barras RMS normalizadas para a waveform da tela Song Select.

### Etapa 2 — STFT e Separação Harmônico-Percussiva (HPSS)
- Janela de Hann de tamanho `N = 2048`, passo `hop = 512` (~`11.61 ms` por frame, resolução de `21.53 Hz` por bin) usando FFT do `NWaves`.
- Calcula espectrograma de magnitude comprimida logaritmicamente: $S_{\log}[t, f] = \ln(1 + 10 \cdot |X[t, f]|)$.
- **HPSS (Fitzgerald):**
  - Filtro de mediana temporal (17 frames ≈ `200 ms`) em cada bin de frequência → componente **Harmônico** $H[t, f]$ (vocais, synths, guitarras sustentadas).
  - Filtro de mediana frequencial (17 bins ≈ `365 Hz`) em cada frame de tempo → componente **Percussivo** $P[t, f]$ (bumbo, caixa, chimbal, transientes secos).
  - Máscaras suaves de Wiener:
    $$M_H = \frac{H^2}{H^2 + P^2 + \epsilon}, \quad M_P = \frac{P^2}{H^2 + P^2 + \epsilon}$$
    obtendo $S_H = M_H \cdot S_{\log}$ e $S_P = M_P \cdot S_{\log}$.

### Etapa 3 — Curvas Multi-Banda de Spectral Flux e Energia
Para cada frame $t$, calculamos o **Spectral Flux half-wave rectified** ($\sum_f \max(0, E[t,f] - E[t-1,f])$) em 4 canais especializados:
1. **Kick / Sub-bass (`20–160 Hz` em $S_P$):** Batidas principais e downbeats.
2. **Snare / Mid-Perc (`160–2500 Hz` em $S_P$):** Caixa, palmas, contratempo.
3. **High-Perc (`2500–10000 Hz` em $S_P$):** Chimbal, pratos, divisões rápidas.
4. **Melody / Vocal (`200–3500 Hz` em $S_H$):** Início de notas melódicas/vocais + **Centroide Espectral Harmônico** (usado para guiar variação de altura/ângulo das notas) + **Envelope de Sustentação Harmônica** (identifica trechos sustentados ideais para Sliders).
5. **Curva de Energia Macro (RMS suavizado em janelas de 2s e 8s):** Classifica cada momento em baixa energia (intro/verso/break), média energia e pico/refrão (clímax), escolhendo também automaticamente o ponto inicial do **preview de áudio** no refrão mais energético.

### Etapa 4 — Detecção de BPM, Mudanças de Andamento e Offset (`TimingPoints` Dinâmicos — confirmado)
1. Constrói envelope de novidade rítmica combinado: $O[t] = 1.4 \cdot \text{Kick}[t] + 1.0 \cdot \text{Snare}[t] + 0.4 \cdot \text{High}[t]$.
2. **Estimativa Global + Refinamento Fino:** Autocorrelação + Banco de Filtros Pente (Comb-Filter) em `[70, 200]` BPM com prior log-normal em ~`128 BPM` (resolvendo ambiguidade de metade/dobro do BPM), seguido de refinamento sub-`0.01 BPM` via regressão de fase sobre os picos fortes.
3. **Detecção por Janelas e Beat Tracking (BPM Variável / Ao Vivo):**
   - Executa rastreamento dinâmico de batidas (DP beat tracker estilo Ellis) e avaliação de andamento por janelas deslizantes (ex.: janelas de `8–12 s` com overlap de `50%`).
   - Se o desvio acumulado de fase permanecer estável (`< 15 ms` ao longo da faixa — caso típico de pop/eletrônica de estúdio), consolida em um único `TimingPoint` ultra-estável.
   - Se detectar mudança real de andamento ou drift contínuo (rock ao vivo, anime com troca de BPM), segmenta e emite múltiplos `TimingPoint`s (`StartTimeMs`, `BeatLengthMs`), mantendo sliders, ticks, fraseamento e snaps sincronizados ao longo de toda a música (exibindo faixa de BPM como `120–160 BPM` no Song Select quando aplicável).
4. **Alinhamento de Offset por Seção:** para cada `TimingPoint`, busca fase $\phi \in [0, \text{beatPeriodMs})$ em passos de `2 ms` maximizando alinhamento de Kick+Snare em tempos `1/1` e `1/2` → precisão típica `< 10 ms`.

### Etapa 5 — Seleção de Eventos e Escalonamento das 3 Dificuldades
Picos locais acima de limiar adaptativo $T[t] = \mu_{\text{win}}[t] + k \cdot \sigma_{\text{win}}[t]$ são extraídos e ajustados (snapped) ao beat grid quando caem a até `±28 ms` de uma subdivisão válida (mantendo transientes fortes fora de grade caso a música tenha leve variação de tempo).

| Parâmetro | Easy | Normal | Hard |
|---|---|---|---|
| **AR / CS / OD / HP** | `5.0 / 3.0 / 4.0 / 3.0` | `7.5 / 4.0 / 6.5 / 5.0` | `9.0 / 4.5 / 8.0 / 6.5` |
| **Subdivisões** | `1/1` e `1/2` mais fortes | `1/1` e `1/2` (kicks + snares + melodia forte) | `1/1`, `1/2` e `1/4` (percussão + vocal/melodia) |
| **Intervalo mín. (IOI)** | `max(1 beat, 340 ms)` | `max(1/2 beat, 185 ms)` | `max(1/4 beat, 95 ms)` |
| **Sliders** | Retos / arco suave em sustentações ≥ 1 beat, sem repeat | Curvos (Bezier/Catmull) em sustentações ≥ 1/2 beat, repeat raro | Curvos expressivos + reverse sliders (1–2 repeats) em contra-batidas |
| **Streams / Jumps** | Sem streams; espaçamento amplo e calmo | Jumps moderados no refrão; duplas ocasionais | Bursts/streams de 3–7 notas em 1/4 + jumps energéticos no refrão |
| **Spinners** | Máx. 1 spinner curto no maior clímax | 1–2 spinners em platôs de alta energia (≥ 1.5s sem onsets densos) | Spinners em clímax longos ou builds finais |
| **Hitsounds automáticos** | Kick → `normal`, Clímax → `finish` | Kick → `normal`, Snare → `clap`, Destaque → `whistle` | Mapeamento completo por banda: Kick→`normal`, Snare→`clap`, Melodia/Agudo→`whistle`, Início de refrão/crash→`finish` |

### Etapa 6 — Algoritmo Ergonômico de Fluxo (Coordenadas X/Y e Curvas)
Em vez de sortear posições independentes, um cursor virtual de geração caminha pelo playfield respeitando ergonomia real de osu!:

1. **Distância limitada por velocidade e energia:**
   - Para um intervalo $\Delta t$ entre dois objetos:
     $$d = \text{clamp}\big(v_{\text{base}}(\text{diff}, \text{energy}) \cdot \Delta t,\; d_{\min},\; d_{\max}(\Delta t)\big)$$
   - **Streams rápidos (`Δt ≤ 150 ms`):** espaçamento curto e contínuo (`0.7×` a `1.15×` raio) seguindo arco suave (fácil de ler e acompanhar).
   - **Ritmo médio (`150–350 ms`):** fluxo fluido (`1.8×` a `3.2×` raio).
   - **Jumps de refrão (`≥ 1/2 beat` em alta energia):** saltos expressivos (`3.5×` a `5.5×` raio), mas **sempre limitados** por uma velocidade máxima confortável da dificuldade (impedindo teleportes impossíveis de canto a canto em ritmos rápidos).
2. **Momento Angular e Contorno Melódico:**
   - Mantém direção $\theta$ e curvatura angular $\omega$. Em sequências da mesma frase musical, $\theta$ gira gradualmente formando arcos, ondas e padrões geométricos naturais (triângulos, zigue-zagues limpos em jumps, arcos em streams).
   - A variação do **Centroide Harmônico** (nota mais aguda vs. mais grave) inclina sutilmente o ângulo/altura, criando sensação sinestésica entre música e movimento.
3. **Campo Repulsivo de Bordas (Safe Margins):**
   - Sempre que o próximo passo se aproxima da margem segura `[48..464] × [48..336]`, a direção é suavemente curvada de volta para o centro (nunca "quicando" de forma abrupta e nunca saindo da tela).
4. **Geração de Curvas de Slider:**
   - Ponto inicial $P_0$ segue o fluxo; ponto final $P_{\text{end}}$ é posicionado à distância proporcional à duração $\times$ `sliderVelocity` dentro da área segura; pontos intermediários $P_1, (P_2)$ recebem deslocamento perpendicular proporcional à energia/curvatura da frase → curva Bezier/Catmull-Rom suave cuja cauda entrega o cursor apontando naturalmente para o próximo objeto!
5. **Fraseamento (New Combo):**
   - A cada 4 ou 8 tempos (ou troca de seção / pós-spinner / pausa > 1.2s), inicia novo combo (`1`, próxima cor da paleta) e renova levemente a curvatura do fluxo.

### Etapa 7 — Estimativa de Star Rating (★)
- Calcula dois canais de esforço (**Aim Strain** baseado na velocidade/ângulo entre objetos e **Speed Strain** baseado na densidade temporal `1/Δt`) com decaimento exponencial em janelas de `400 ms`, agregando os picos com pesos geométricos (`0.9^i`) — mesmo princípio do calculador de dificuldade do osu!, calibrado para gerar faixas coerentes (~`1.5–2.5★` Easy, `3.0–4.3★` Normal, `4.8–6.5★` Hard).

---

## 7. Experiência Visual, Telas e Polimento Moderno

- **Direção estética e Sistema de Temas (confirmado pelo usuário):**
  - Arquitetura orientada a temas (`ThemeManager` + `UiTheme` + parâmetros de shader GLSL) com troca **em tempo real** no Settings Overlay (sem reiniciar o jogo), afetando Menu, HUD, Hit Circles, Sliders, Spinners, Cursor Trail e Shader de fundo:
    1. **Neon Glass *(Padrão — Opção 1 aprovada)*:** Dark glassmorphism inspirado no osu!lazer — fundo `#0B0E17` com capa borrada por shader, painéis translúcidos com bordas finas luminosas em **ciano (`#00E5FF`)** e **magenta (`#FF2E93`)**, círculos/sliders nítidos com glow equilibrado e waveform em gradiente ciano→magenta.
    2. **Frutiger Aero:** Estética cristalina luminosa estilo vidro líquido — degradês céu azul-celeste (`#38BDF8`), água-marinha (`#2DD4BF`), verde-menta (`#4ADE80`) e branco translúcido, painéis glossy com brilho especular vítreo superior, bokeh/bolhas suaves no shader de fundo e círculos/sliders translúcidos com brilho cristalino.
    3. **Monochrome Minimal (Preto & Branco):** Minimalismo extremo de alto contraste — fundo preto profundo (`#050507`), painéis carbono/grafite com linhas finas de `1px`, tipografia e círculos em **branco puro (`#FFFFFF`)** e escalas de cinza limpas (sem poluição cromática, máxima leitura em mapas rápidos).
    4. **Monochrome Light (Branco & Preto Minimalista):** Variante invertida minimalista clara — fundo off-white/cinza gelo suave (`#F2F4F8` no menu, cinza-grafite/escuro opcional no dim da gameplay), contornos e elementos em preto fosco (`#111318`) e cinza neutro para quem curte estética editorial clean.
  - Animações suaves em todos os temas via interpolação exponencial (damping frame-rate independent).
- **Fluxo de Telas:**
  1. **Song Select (Tela Principal):**
     - Fundo full-screen com capa do MP3 selecionada (blur GLSL + dim suave) ou shader ondulado reativo ao espectro de áudio.
     - Suporte a **drag-and-drop de `.mp3`** em qualquer ponto da janela (com highlight visual ao arrastar) + botão **"Importar MP3"** (abre diálogo nativo do Windows).
     - Lista lateral esquerda de músicas da biblioteca local (com busca rápida/scroll suave) + botão excluir/regerar.
     - Preview de áudio automático começando no refrão + **barra de Waveform interativa** (clicável para ouvir qualquer trecho) e mini visualizador de espectro.
     - Painel direito com **3 Cards de Dificuldade** (Easy / Normal / Hard) exibindo **Star Rating (★)**, **BPM**, **Duração**, badges de `AR/CS/OD/HP`, melhor Score/Grade local, botão **"Regerar Mapas"** e botão **JOGAR**.
     - Barra superior limpa com acesso ao **Settings Overlay** (`Ctrl+O` ou ícone de engrenagem).
  2. **Modal de Análise:** Aparece durante os ~1–2s de importação de um novo `.mp3`, mostrando barra de progresso e etapa atual (Decodificando → Separando Harmonia/Percussão → Detectando BPM → Gerando Fluxo).
  3. **Gameplay Screen:**
     - **Playfield aberto sem contorno/quadrado visível (confirmado):** O espaço lógico `512 × 384` permanece centralizado para manter a ergonomia das distâncias em qualquer monitor, mas **nenhuma moldura ou retângulo** é desenhado ao redor do playfield — o fundo borrado/escurecido (`0%–100%` dim, padrão `75%`) ocupa 100% da tela de ponta a ponta exatamente como no osu!, dando sensação total de liberdade visual.
     - HUD limpo nas extremidades da tela: Barra de HP animada (topo-esquerdo), Score com rolagem suave + Accuracy % (topo-direito), anel/barra de progresso da música, Combo pulsante (inferior-esquerdo), **Key Overlay** (`K1/K2/M1/M2` no lado direito) e **Hit Error Bar** (inferior-central).
     - Feedback visual: partículas leves em acertos `300`, flash sutil de Combo Burst a cada múltiplo de `50x` combo, approach circles nítidos via shader SDF, sliders sem emendas, spinner neon full-screen — todos adaptados dinamicamente ao tema selecionado.
  4. **Pause Overlay (`Esc`) & Fail Overlay:**
     - Resume com contagem curta suave (`~1s` com pequeno rewind de contexto para não morrer no instante do retorno), Quick Retry (`` ` ``), abrir Settings sem sair da música, ou voltar ao Song Select.
  5. **Settings Overlay (em tempo real):**
     - Toggle **Raw Input (Mouse)** (ligado = mouse raw com sensibilidade `0.4x` – `3.0x`; desligado = cursor absoluto compatível com tablet) + tamanho do cursor (`0.5x` – `2.0x`) + toggle de Cursor Trail.
     - Toggle: **Desativar botões do mouse durante gameplay**.
     - Remapeador de teclas interativo: `Key 1`, `Key 2`, `Pause`, `Quick Retry`.
     - Volumes independentes: `Master`, `Música`, `Hitsounds (SFX)` + **Offset Global de Áudio** (`-150 ms` a `+150 ms`) com botão de teste rítmico.
     - Visuais: **Seletor de Tema Visual** (`Neon Glass` / `Frutiger Aero` / `Monochrome Dark` / `Monochrome Light` com aplicação instantânea), `Background Dim` (`0%–100%`), Limite de FPS (`144 / 240 / 360 / VSync / Sem limite`), toggle opcional de `No-Fail`.
  6. **Results Screen:**
     - Emblema animado da nota (`SS / S / A / B / C / D`), Score total, Max Combo, Accuracy %, contagem `300 / 100 / 50 / Miss`, gráfico de distribuição de erro de timing (média ms adiantado/atrasado) e botões **Jogar Novamente** / **Voltar às Músicas**.

---

## 8. Estrutura de Pastas e Game Loop

### 8.1 Estrutura da Solution (`OsuDaShopee.sln`)
```text
e:\OSU DA SHOPEE\
├── OsuDaShopee.sln
├── docs/superpowers/specs/
├── src/
│   ├── OsuDaShopee.Core/                # Lógica pura (.NET 9), 100% testável sem GPU/áudio
│   │   ├── Beatmaps/                    # Modelos (BeatmapSet, Beatmap, HitCircle, Slider, Spinner, TimingPoint)
│   │   ├── Math/                        # Bezier, Catmull-Rom, ArcLengthCurve, PlayfieldTransform
│   │   ├── Gameplay/                    # Ruleset (AR/CS/OD/HP), JudgmentEngine, ScoringEngine, GradeCalculator
│   │   ├── Generator/                   # Pipeline MP3→Beatmap
│   │   │   ├── SpectralAnalyzer.cs      # STFT (NWaves) + HPSS + Flux multi-banda + Energia
│   │   │   ├── TempoDetector.cs         # Autocorrelação + Comb-filter BPM + Offset phase alignment
│   │   │   ├── OnsetSelector.cs         # Limiar adaptativo + seleção Easy/Normal/Hard
│   │   │   ├── FlowPlacer.cs            # Algoritmo ergonômico X/Y, curvas de slider e New Combos
│   │   │   ├── StarRatingCalculator.cs  # Aim + Speed strain estimator
│   │   │   └── BeatmapGeneratorPipeline.cs
│   │   └── Settings/                    # UserSettings (JSON serializável)
│   ├── OsuDaShopee.Audio/               # Engine de áudio Windows de baixíssima latência
│   │   ├── AudioEngine.cs               # NAudio WasapiOut/WasapiPlayer EventSync
│   │   ├── RhythmAudioMixer.cs          # ISampleProvider lock-free (música PCM + 32 vozes hitsound)
│   │   ├── SyncClock.cs                 # Relógio hardware WASAPI + interpolação Stopwatch/PLL
│   │   ├── Mp3Decoder.cs                # MediaFoundationReader → float[] mono (DSP) & stereo (playback) + ID3 TagLibSharp
│   │   └── ProceduralHitsounds.cs       # Síntese DSP dos hitsounds clássicos (+ override opcional assets/skin/)
│   └── OsuDaShopee.Game/                # Executável Raylib-cs (renderização, shaders, input, UI)
│       ├── Program.cs                   # Entry point ([STAThread]), loop principal de alta taxa
│       ├── Platform/                    # RawInputCursor, NativeFileDialog (comdlg32 P/Invoke)
│       ├── Rendering/                   # ShaderLibrary (GLSL em memória: SDF circle, slider depth, blur, bg), SliderRenderer (FBO), CursorTrailRenderer, FontManager
│       ├── Screens/                     # ScreenManager, SongSelectScreen, GameplayScreen, ResultsScreen, PauseOverlay, SettingsOverlay
│       ├── Storage/                     # LibraryRepository (persistência ./Library/ em JSON + scores + capas)
│       └── UI/                          # Primitivos modernos reutilizáveis (GlassPanel, NeonButton, SmoothSlider, WaveformWidget, KeybindPicker)
└── tests/
    └── OsuDaShopee.Core.Tests/          # Testes xUnit (regras OD/AR/CS/HP, curvas, BPM/HPSS sintético, ergonomia do Flow)
```

### 8.2 Core Game Loop (Alta Taxa de Quadros + Sincronização)
```text
Loop principal (sem Thread.Sleep impreciso; alvo 144/240/360+ FPS ou VSync):
1. Poll Frame Delta (Stopwatch high-res) & Raw Input:
   - Captura teclas configuradas + botões do mouse (respeitando bloqueio em gameplay)
   - Atualiza VirtualCursor via Raylib.GetMouseDelta() * sensitivity (quando em gameplay)
   - Registra novo ponto no CursorTrail
2. Update SyncClock:
   - Consulta posição hardware WASAPI + aplica PLL sobre Stopwatch → currentTimeMs
3. Update Screen Ativa (Gameplay):
   - Avalia objetos na janela ativa [currentTimeMs - 400ms .. currentTimeMs + preemptMs]
   - Processa cliques contra objeto mais antigo (notelock), tracking de sliders, delta angular de spinners
   - Dispara hitsounds instantaneamente na fila lock-free do RhythmAudioMixer
   - Atualiza HP, combo, score, partículas e barra de Hit Error
4. Render Pass (GPU / Raylib-cs):
   - Pass A (offscreen, sob demanda): atualiza cache de RenderTexture2D dos sliders prestes a aparecer
   - Pass B (backbuffer): Fundo borrado/dimmed edge-to-edge (sem borda de playfield) → Objetos em ordem reversa de tempo (mais novo atrás, próximo hit sempre por cima!) → Partículas & Julgamentos → HUD & Key Overlay → Cursor + Trail
```

---

## 9. Roadmap de Implementação (Do MVP Jogável ao Produto Polido)

### Fase 1 — MVP Jogável End-to-End (Vertical Slice)
- Scaffold da solution `.NET 9` (`Core`, `Audio`, `Game`, `Core.Tests`) + pacotes NuGet verificados compilando limpo.
- `AudioEngine` (NAudio WASAPI) + `RhythmAudioMixer` + `SyncClock` + `ProceduralHitsounds`.
- Janela `Raylib-cs` com `RawInputCursor`, sensibilidade, cursor trail, dual input (`Z`/`X` + mouse) e bloqueio de clique do mouse.
- `GameplayScreen` jogável com **Hit Circles** (shader SDF nítido, approach circles, combo, OD 300/100/50/Miss, score, accuracy, hit-error bar) usando um beatmap sintético/teste + testes unitários do ruleset.

### Fase 2 — Sliders, Spinners e Ciclo Completo de Partida
- Matemática de curvas **Bezier/Catmull-Rom** com tabela de comprimento de arco uniforme + testes unitários.
- `SliderRenderer` em `RenderTexture2D` com depth/SDF shader (zero artefatos de sobreposição), slider ball, follow circle, ticks e repeat arrows.
- Mecânica completa de **Spinner** (ângulo acumulado, RPM, bônus).
- Sistema de **HP Drain/Recovery**, telas de **Pause** (com resume suave), **Fail** e **Results Screen** (Grades SS–D + gráfico de Hit Error).

### Fase 3 — Motor Procedural MP3 → Beatmap (DSP Completo)
- `Mp3Decoder` (MediaFoundation + TagLibSharp capa/ID3 + waveform summary).
- `SpectralAnalyzer` (STFT via NWaves + HPSS + 4 bandas de Spectral Flux + centroide harmônico + curva de energia macro).
- `TempoDetector` (BPM global sub-0.01 + rastreamento dinâmico/janelas emitindo múltiplos `TimingPoint`s em faixas variáveis + alinhamento de offset) + testes unitários em faixas sintéticas (click tracks fixos, degraus de BPM e sinais seno + impulso).
- `OnsetSelector` (Easy/Normal/Hard ciente de múltiplos `TimingPoint`s), `FlowPlacer` (algoritmo ergonômico com campo repulsivo de bordas e curvas de slider), calibração automática de HP drain para garantir SS sobrevivível e `StarRatingCalculator` + testes automatizados garantindo limites de tela e velocidade segura.

### Fase 4 — UI Moderna, Unicode/CJK, Biblioteca Local e Polimento Final
- `FontManager` com cadeia de fallback Windows (`Segoe UI` + fontes CJK) e atlas dinâmico sob demanda (títulos em PT-BR/EN/JP/KR/ZH nítidos).
- **Song Select Screen** completa: drag-and-drop de `.mp3`, botão Importar MP3 nativo, modal de análise em background, biblioteca persistente em `./Library/<songId>/` (copiando o `.mp3`), preview automático no refrão, waveform interativa, visualizador de espectro, 3 Cards de Dificuldade (com suporte a faixa de BPM) + botão "Regerar Mapas".
- **Settings Overlay** completo em tempo real (seletor de temas `Neon Glass` / `Frutiger Aero` / `Monochrome Dark` / `Monochrome Light`, toggle Raw Input + sensibilidade, remapeamento de teclas, toggle mouse buttons, volumes Master/Music/SFX, offset global com teste, background dim, FPS cap, tamanho do cursor, No-Fail).
- Polimento audiovisual final: fundo edge-to-edge sem moldura no gameplay com capa borrada por shader GLSL + fallback shader reativo temático (ondas neon, bolhas/vidro Frutiger Aero, minimalismo monocromático), combo bursts (50x), partículas de acerto, micro-animações de transição entre telas e verificação rigorosa de latência, estabilidade e build limpo.

---

## 10. O Que Fica em Aberto para a Implementação
- Ajustes finos dos coeficientes numéricos de limiar adaptativo do `OnsetSelector`, pesos exatos do `StarRatingCalculator` e detalhes de síntese DSP dos hitsounds (serão calibrados com testes automatizados e ajustes auditivos durante as Fases 1 e 3).
- Detalhes finos de síntese visual/shader de cada tema (`Neon Glass`, `Frutiger Aero`, `Monochrome Dark`, `Monochrome Light`) e curvas de easing das transições de tela dentro da direção definida na Seção 7.
