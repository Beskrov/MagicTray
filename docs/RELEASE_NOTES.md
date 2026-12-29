## MagicTray v1.7.5 — Smooth Cooling Score v2 & Unified Color Scale

A quick calibration update for **v1.7** delivering a smooth, monotonic Cooling Score across laptops and desktops, relative cool-down recovery scoring, smarter Combo CPU+GPU blending, and one unified `80+ / 60–79 / <60` color scale across the app and Online Leaderboard.

### Highlights (EN)
- **Smooth & Fair Cooling Score (0–100):** removed the 95 °C cliff so cooler laptops always score higher than hotter ones; stopped brief 1-second spikes without throttling from flagging false warnings; switched cool-down evaluation to relative heat recovery; skipped false TGP penalties on cool GPUs hitting voltage limits; blended CPU+GPU cooling scores in Combo mode while keeping the worse score as a safety floor below 65.
- **Unified Color Scale & Combo Card Parity:** green (`80+`), amber (`60–79`), and red (`<60`) now match across the benchmark header card, run history table, summary, HTML reports, and Online Leaderboard.

### Основные изменения (RU)
- **Плавная и честная оценка охлаждения (0–100):** убрана ступенька на `95 °C` (более холодный ноутбук всегда выше более горячего); 1-секундные пики без просадки больше не помечаются как троттлинг; остывание оценивается по доле сброшенного нагрева; холодные видеокарты с упором в предел напряжения не получают ложный штраф; в комбо-тесте учитываются оба чипа с жёстким порогом безопасности ниже `65`.
- **Единая покраска и совпадение карточки Комбо:** зелёный **`80+`**, жёлтый **`60–79`**, красный **`< 60`** теперь одинаковы в шапке бенчмарка, истории прогонов, итогах, HTML-отчёте и онлайн-таблице (карточка в режиме Комбо совпадает с итогами и таблицей).

### 主要更新 (ZH)
- **平滑且公平的散热评分 (0–100)：** 消除 95 °C 评分跳变，确保更凉机型始终高于更热机型；避免无降频的瞬时峰值误报；降温按相对回落比例评估；低温触及电压墙的显卡不再误扣功耗分；组合测试综合评估 CPU+GPU 并在低于 65 分时保留下限保护。
- **统一色阶与组合卡片同步：** 应用内的卡片、历史表、报告及在线榜单统一采用 **80+ 绿 / 60–79 黄 / <60 红**。
