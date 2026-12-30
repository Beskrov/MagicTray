// Copyright (c) MagicTray Contributors. Licensed under GPL-3.0.
// Zero-dependency EN/RU/ZH frontend for the MagicTray Laptop Benchmark Leaderboard.

const I18N = {
  en: {
    title: 'MagicTray Laptop Leaderboard',
    subtitle: 'Anonymized real-world CPU, GPU & cooling results from Windows laptops',
    btnDownload: 'Download MagicTray',
    btnStar: '★ Star',
    btnSubmit: '🏆 Submit Result',
    btnRepo: 'GitHub Repository',
    btnReset: 'Reset',
    btnColFilter: '▾ Filter',
    kpiRuns: 'Total Runs',
    kpiModels: 'Unique Models',
    kpiVerified: 'Verified Runs',
    kpiVerifiedSub: 'Official MagicTray releases',
    kpiLeaders: 'Combo Leader',
    kpiLeadersFallbackGpu: 'GPU Leader',
    kpiLeadersFallbackCpu: 'CPU Leader',
    kpiLeaderTip: 'Click to open leader details',
    kpiTopCpu: 'Top CPU MC',
    kpiTopGpu: 'Top GPU',
    kpiEffCpu: 'CPU Eff.',
    kpiEffGpu: 'GPU Eff.',
    viewRuns: 'All Runs',
    viewModels: 'By Model (Medians)',
    searchPlaceholder: 'Search model, CPU, GPU, @author, RAM, SSD...',
    filterBrand: 'Brand',
    filterModel: 'Model',
    filterGpu: 'GPU',
    filterStockOnly: 'Stock only',
    filterStockTip: 'Exclude overclock, downclock, and manual CPU/GPU limits for fair stock comparison',
    filterVerified: '✓ Verified only',
    filterVerifiedTip: 'Show only runs from official MagicTray releases',
    optAll: 'All',
    optAllModels: 'All models',
    optAllCpus: 'All CPUs',
    optAllGpus: 'All GPUs',
    optAllBios: 'All modes',
    optAllTags: 'All tags',
    optAllVer: 'All versions',
    optAc: 'AC (Plugged in)',
    optBattery: 'Battery',
    optStock: 'Stock',
    optOc: '▲ Overclock (+)',
    optLimited: '▼ Downclock / ≤ limit',
    optCpuUncapped: 'No manual CPU limits',
    optCpuCapped: 'With CPU limits',
    colLaptop: 'Laptop & Hardware',
    colCombo: 'Combo',
    colSc: 'CPU SC',
    colMc: 'CPU MC',
    colGpu: 'GPU',
    colCooling: 'Cooling',
    colConditions: 'Conditions',
    colBuy: 'Buy',
    buyBtnDefault: '🛒 Buy ↗',
    effUnit: 'pts/W',
    effHigherBetter: 'higher is better',
    effTipCpu: 'CPU Multi-Core efficiency (pts/W) — higher is better',
    effTipDgpu: 'dGPU efficiency (pts/W of board TGP) — higher is better',
    effTipIgpu: 'iGPU efficiency (pts/W of full SoC package for fair Intel vs AMD comparison) — higher is better',
    colCompareTip: 'Check a row to compare all other rows against it in %',
    comparingVs: (name) => `Comparing vs: ${name}`,
    subCpuMetrics: 'GHz · W · °C · pts/W',
    subGpuMetrics: 'MHz · W · °C · pts/W',
    subCoolingMetrics: '0–100 · ⚡ W',
    popSortByTitle: 'Sort column by',
    sortOptScore: 'Score',
    sortOptClock: 'Clock',
    sortOptTemp: 'Temp °C',
    sortOptPower: 'Power W',
    sortOptEff: '⚡ Efficiency',
    sortOptCoolScore: '❄ Cooling (0–100)',
    sortOptCoolWatts: '⚡ Thermal budget (W)',
    sortShortClockCpu: 'GHz',
    sortShortClockGpu: 'MHz',
    sortShortTemp: '°C',
    sortShortPower: 'W',
    sortShortEff: 'pts/W',
    sortShortCoolWatts: '⚡ W',
    coolWattsTipDgpu: (total, cpuW, gpuW) => `Sustained combined CPU + GPU thermal budget: ${total} W (CPU ${cpuW} + GPU ${gpuW} W)`,
    coolWattsTipIgpu: (total) => `Sustained total SoC/APU thermal budget (CPU + iGPU): ${total} W`,
    coolWattsTipSimple: (total) => `Sustained combined CPU + GPU thermal budget: ${total} W`,
    coolScopeSplit: 'CPU → GPU',
    coolScopeCombined: 'CPU + GPU',
    coolScopeCpu: 'CPU only',
    coolScopeGpu: 'GPU only',
    coolScopeSplitTip: 'CPU and GPU tested sequentially at full power',
    coolScopeCombinedTip: 'Simultaneous CPU + GPU load (shared thermal loop and charger)',
    coolScopeCpuTip: 'CPU tested only — excluded from combined cooling medians',
    coolScopeGpuTip: 'GPU tested only — excluded from combined cooling medians',
    popRunTypeTitle: 'Test Type',
    optAllTypes: 'All test types',
    typeCombo: '◆ Combo (CPU + GPU)',
    typeCpu: '■ CPU only',
    typeDgpu: '▲ dGPU only',
    typeIgpu: '● iGPU only',
    badgeCombo: '◆ Combo',
    badgeCpu: '■ CPU',
    badgeDgpu: '▲ dGPU',
    badgeIgpu: '● iGPU',
    popHwTitle: 'Hardware Filter',
    popCpuLabel: 'Processor (CPU)',
    popGpuModelLabel: 'Graphics (GPU)',
    popCpuCapTitle: 'CPU Limits',
    popGpuTuneTitle: 'GPU Tuning',
    popCondTitle: 'Test Conditions & Maintenance',
    popBiosLabel: 'BIOS Power Mode',
    popPowerLabel: 'Power Source',
    popPresetLabel: 'Duration Preset',
    popTagLabel: 'Condition / Age / Mods',
    popVerLabel: 'Benchmark Version',
    hintMedians: 'Medians are grouped by model, CPU, GPU, and power mode · Combo score includes full combo runs only.',
    hintMediansCpu: 'CPU-only medians are grouped by model, CPU, and power mode.',
    hintRuns: 'Check ☑ on any row to compare others in %, or click ▾ in headers (Excel-style) to filter.',
    submitModalTitle: 'How to submit your laptop',
    submitModalSub: 'Anonymized results straight from MagicTray',
    submitStep1: 'Download and run the official MagicTray release (portable single .exe, no installer).',
    submitStep2: 'Open “Laptop Checkup → Step 5 (CPU / GPU Benchmark)” and run “Full Combo” (or standalone CPU / GPU).',
    submitStep3: 'Click “🏆 Submit to Online Leaderboard…” inside the app — MagicTray prepares an anonymized JSON and opens GitHub (free GitHub account required).',
    submitAlreadyHaveJson: 'Already have JSON? Open GitHub →',
    activeColFilters: 'Active filters:',
    emptyTitle: 'Be the first on the leaderboard!',
    emptyBody: 'No benchmark entries have been published yet. Run a clean benchmark in MagicTray and submit your anonymized result in 2 clicks.',
    emptyStep1: 'Open MagicTray → Laptop Checkup → Step 5 (CPU / GPU Benchmark).',
    emptyStep2: 'Run “Full Combo” (or standalone CPU / GPU).',
    emptyStep3: 'Click “🏆 Submit to Leaderboard” — MagicTray prepares an anonymized JSON payload and opens a prefilled GitHub Issue.',
    noMatchesTitle: 'No matching results',
    noMatchesBody: 'Try unchecking “Stock only”, clearing column filters, or changing your search query.',
    footerPrivacy: 'All entries are anonymized — no serial numbers, Windows usernames, paths, IP/MAC addresses, or hostnames.',
    footerStarNote: '★ Star MagicTray on GitHub — it\'s free and helps the project grow.',
    footerContacts: 'Project & contacts:',
    footerSupport: 'Support:',
    linkEmail: 'Email',
    supportCloudTips: '♥ CloudTips (RU / SBP)',
    supportTributeWeb: '♥ Tribute Web',
    modalViewIssue: 'View GitHub Issue',
    modalCopyLink: '🔗 Copy Link',
    linkCopied: 'Link copied!',
    modalCopy: 'Copy Summary',
    copied: 'Copied!',
    secScores: 'Benchmark Scores',
    secCpu: 'Processor (CPU)',
    secGpu: 'Graphics (GPU)',
    secHardware: 'System Hardware',
    secConditions: 'Test Conditions',
    verifiedBadge: 'Verified',
    unverifiedBadge: 'Manually approved',
    runsCount: (n) => `${n} run${n === 1 ? '' : 's'}`,
    runsAndAuthors: (r, a) => `${r} run${r === 1 ? '' : 's'} · ${a} user${a === 1 ? '' : 's'}`,
    showingCount: (shown, total) => shown === total ? `${total} run${total === 1 ? '' : 's'}` : `Showing ${shown} of ${total} runs`,
    showingModelsCount: (models, matchedRuns, totalRuns) => matchedRuns === totalRuns
      ? `${models} config${models === 1 ? '' : 's'} (from ${totalRuns} run${totalRuns === 1 ? '' : 's'})`
      : `${models} config${models === 1 ? '' : 's'} (from ${matchedRuns} of ${totalRuns} runs)`,
    groupMixedTuning: 'Stock + tuned',
    groupTunedOnly: 'Tuned',
    variousCount: (n) => `Various (${n})`,
    showGroupRunsBtn: (n) => `Show all ${n} runs →`,
    updatedAt: (d) => `Updated ${d}`,
    kpiVerifiedMini: (ver, manual) => (manual > 0 ? `✓ ${ver} verified · ${manual} manual` : `✓ ${ver} verified`),
    powerAc: '⚡ AC',
    powerBattery: '🔋 Battery',
    ocStock: 'Stock',
    vramSharedShort: 'Shared (RAM)',
    vramSharedBiosShort: (gb) => `Shared (BIOS ${gb} GB)`,
    vramDedicatedModal: (gb, vramType) => vramType ? `${gb} GB ${vramType} (dedicated)` : `${gb} GB (dedicated)`,
    vramSharedModal: (biosGb, sharedGb) => biosGb && sharedGb
      ? `Up to ${biosGb + sharedGb} GB (BIOS ${biosGb} GB + shared ${sharedGb} GB)`
      : sharedGb
        ? `Up to ${sharedGb} GB (shared RAM, WDDM)`
        : biosGb
          ? `Shared RAM (BIOS ${biosGb} GB)`
          : 'Shared with RAM',
    vramGb: (gb, vramType) => vramType ? `${gb} GB ${vramType}` : `${gb} GB VRAM`,
    dispInternal: 'Built-in',
    dispExternal: 'External',
    tags: {
      brand_new: 'Brand new',
      dust_cleaned: 'Dust cleaned',
      repaste_cpu: 'Repasted / PTM7950',
      repaste_gpu: 'Repasted / PTM7950',
      stock_unserviced: 'Long unserviced',
      age_lt_6m: 'Under 6m',
      age_6_12m: '6–12m',
      age_1_2y: '1–2y',
      age_2_3y: '2–3y',
      age_3y_plus: '3+ yrs',
      undervolt: 'Undervolt',
      custom_power_limits: 'Custom TDP / PL',
      cooling_pad: 'Cooling pad',
      thermal_mod: 'Liquid metal / cooling mod',
    },
    labels: {
      combo: 'Combo Score',
      sc: 'CPU Single-Core',
      mc: 'CPU Multi-Core',
      cpuScore: 'CPU Composite',
      gpuScore: 'GPU Score',
      cooling: 'Cooling Score (CPU → GPU)',
      coolingCombined: 'Cooling Score (CPU + GPU)',
      coolingWatts: 'Thermal Budget (CPU + GPU)',
      coolingWattsPkgNote: 'total SoC/APU package',
      coolingSingle: 'Cooling (partial)',
      groupTuning: 'Tuning',
      coolDown: 'Cool-down (20s)',
      coolDownSplit: 'Cool-down (CPU / GPU)',
      fanRpm: 'Max Fan RPM / PWM',
      cpuBaseGhz: 'CPU Base Clock',
      warmupDrop: 'Warm-up Drop (info only)',
      comboSoak: 'Simultaneous CPU + GPU',
      coolingMethod: 'Cooling Methodology',
      coolingMethodNote: 'Smooth scale (80+ good, 60–79 warm, <60 hot/throttling): CPU → GPU combines full-power sequential runs; CPU + GPU reflects simultaneous stress; single-chip tests stay gray and are excluded from medians.',
      coolingFlagsLabel: 'Cooling Notices',
      coolingFlagNames: {
        ac_drain: 'Battery drained on AC',
        fan_asymmetry: 'Fan RPM asymmetry',
        fans_stopped: 'Fans stayed idle under load',
        gpu_tdr: 'GPU driver reset (TDR)',
        thermal_autostop: 'Overheat protection auto-stop',
        vram_errors: 'VRAM integrity errors',
      },
      cpuStability: 'CPU Stability',
      gpuStability: 'GPU Stability',
      sampleBreakdown: 'Median Samples (Combo / CPU / GPU)',
      model: 'Laptop Model',
      family: 'System Family',
      author: 'Submitted by',
      cpu: 'CPU',
      gpu: 'GPU',
      vramCap: 'Video Memory',
      ram: 'RAM',
      ramFormFactor: 'RAM Form Factor',
      display: 'Display',
      panelInfo: 'Panel (EDID / HDR)',
      supportedHz: 'Supported Refresh Rates',
      storage: 'Storage (SSD)',
      biosVersion: 'BIOS Version',
      batteryDesign: 'Battery Design Capacity',
      wifi: 'Wi-Fi Adapter',
      cpuTopology: 'CPU Cores / Threads',
      vbsHvci: 'Memory Integrity (VBS/HVCI)',
      vbsOn: 'On',
      vbsOff: 'Off',
      spoilerHardware: 'Full hardware & system passport',
      ssd: 'Storage',
      os: 'OS',
      driver: 'GPU Driver',
      tempMedMax: 'Temp (med / max)',
      startTemp: 'Start Temp',
      powerMedMax: 'Power (med / max)',
      clockMedMax: 'Clock (med / max)',
      efficiencyCpu: 'Efficiency (higher = better)',
      efficiencyGpu: 'Efficiency (higher = better)',
      effBaseTgp: 'board TGP',
      effBasePkg: 'SoC package',
      effBaseGt: 'GT only',
      pkgPowerNote: (w) => `SoC package ${w} W`,
      onboardDgpu: 'Onboard dGPU',
      onboardDgpuDisabled: 'disabled in test',
      onboardDgpuIdle: 'idle in test',
      tgp: 'VBIOS TGP',
      vramTested: 'VRAM Stress Test',
      powerSource: 'Power Source',
      charger: 'Charger / PSU',
      batteryDrop: 'Battery Drop',
      displayOut: 'Display Output',
      bios: 'BIOS Mode',
      powerPlan: 'Windows Power Plan',
      igpuMode: 'iGPU Power Mode',
      igpuModes: { 'Power Saving': 'Power Saving', Balanced: 'Balanced', 'Max Performance': 'Max Performance' },
      turbo: 'CPU Turbo Mode',
      cpuCap: 'CPU Limits',
      gpuCap: 'GPU Limits',
      gpuOc: 'GPU Tuning',
      preset: 'Preset / Bench Ver.',
      tags: 'Condition & Mods',
    },
  },
  ru: {
    title: 'Таблица ноутбуков MagicTray',
    subtitle: 'Обезличенные реальные результаты бенчмарка CPU, GPU и охлаждения ноутбуков Windows',
    btnDownload: 'Скачать MagicTray',
    btnStar: '★ Звезда',
    btnSubmit: '🏆 Отправить результат',
    btnRepo: 'Репозиторий GitHub',
    btnReset: 'Сброс',
    btnColFilter: '▾ Фильтр',
    kpiRuns: 'Всего прогонов',
    kpiModels: 'Моделей ноутбуков',
    kpiVerified: 'Проверенные прогоны',
    kpiVerifiedSub: 'Официальные релизы MagicTray',
    kpiLeaders: 'Лидер Combo',
    kpiLeadersFallbackGpu: 'Лидер GPU',
    kpiLeadersFallbackCpu: 'Лидер CPU',
    kpiLeaderTip: 'Нажмите, чтобы открыть карточку лидера',
    kpiTopCpu: 'Топ CPU MC',
    kpiTopGpu: 'Топ GPU',
    kpiEffCpu: 'Эфф. CPU',
    kpiEffGpu: 'Эфф. GPU',
    viewRuns: 'Все прогоны',
    viewModels: 'По моделям (медианы)',
    searchPlaceholder: 'Поиск: модель, CPU, GPU, @ник, ОЗУ, SSD...',
    filterBrand: 'Бренд',
    filterModel: 'Модель',
    filterGpu: 'GPU',
    filterStockOnly: 'Только сток',
    filterStockTip: 'Скрыть разгон, даунклок и ручные лимиты CPU/GPU для честного сравнения заводских режимов',
    filterVerified: '✓ Только проверенные',
    filterVerifiedTip: 'Показывать только прогоны из официального релиза MagicTray',
    optAll: 'Все',
    optAllModels: 'Все модели',
    optAllCpus: 'Все процессоры',
    optAllGpus: 'Все видеокарты',
    optAllBios: 'Все режимы',
    optAllTags: 'Все теги',
    optAllVer: 'Все версии',
    optAc: '⚡ Сеть (AC)',
    optBattery: '🔋 Батарея',
    optStock: 'Сток',
    optOc: '▲ Разгон (+)',
    optLimited: '▼ Даунклок / ≤ лимит',
    optCpuUncapped: 'Без ручных лимитов CPU',
    optCpuCapped: 'С лимитами CPU',
    colLaptop: 'Ноутбук, железо и автор',
    colCombo: 'Combo',
    colSc: 'CPU SC',
    colMc: 'CPU MC',
    colGpu: 'GPU',
    colCooling: 'Охлаждение',
    colConditions: 'Условия теста',
    colBuy: 'Купить',
    buyBtnDefault: '🛒 Купить ↗',
    effUnit: 'б/Вт',
    effHigherBetter: 'больше — лучше',
    effTipCpu: 'Эффективность CPU Multi-Core (баллов на ватт) — больше — лучше',
    effTipDgpu: 'Эффективность dGPU (баллов на ватт TGP) — больше — лучше',
    effTipIgpu: 'Эффективность iGPU (баллов на ватт всего чипа SoC для честного сравнения Intel и AMD) — больше — лучше',
    colCompareTip: 'Отметьте строку, чтобы сравнить все остальные с ней в %',
    comparingVs: (name) => `Сравнение с: ${name}`,
    subCpuMetrics: 'ГГц · Вт · °C · б/Вт',
    subGpuMetrics: 'МГц · Вт · °C · б/Вт',
    subCoolingMetrics: '0–100 · ⚡ Вт',
    popSortByTitle: 'Сортировка столбца',
    sortOptScore: 'Балл',
    sortOptClock: 'Частота',
    sortOptTemp: 'Темп. °C',
    sortOptPower: 'Потребление Вт',
    sortOptEff: '⚡ Эффективность',
    sortOptCoolScore: '❄ Охлаждение (0–100)',
    sortOptCoolWatts: '⚡ Теплопакет (Вт)',
    sortShortClockCpu: 'ГГц',
    sortShortClockGpu: 'МГц',
    sortShortTemp: '°C',
    sortShortPower: 'Вт',
    sortShortEff: 'б/Вт',
    sortShortCoolWatts: '⚡ Вт',
    coolWattsTipDgpu: (total, cpuW, gpuW) => `Стабильный общий теплопакет CPU + GPU: ${total} Вт (CPU ${cpuW} + GPU ${gpuW} Вт)`,
    coolWattsTipIgpu: (total) => `Стабильный общий теплопакет чипа (CPU + iGPU): ${total} Вт`,
    coolWattsTipSimple: (total) => `Стабильный общий теплопакет CPU + GPU: ${total} Вт`,
    coolScopeSplit: 'CPU → GPU',
    coolScopeCombined: 'CPU + GPU',
    coolScopeCpu: 'только CPU',
    coolScopeGpu: 'только GPU',
    coolScopeSplitTip: 'CPU и GPU проверялись по очереди на полной мощности',
    coolScopeCombinedTip: 'Совместная нагрузка CPU и GPU одновременно (общий нагрев и БП)',
    coolScopeCpuTip: 'Проверен только CPU — не включается в общую медиану охлаждения',
    coolScopeGpuTip: 'Проверена только GPU — не включается в общую медиану охлаждения',
    popRunTypeTitle: 'Тип прогона',
    optAllTypes: 'Все типы тестов',
    typeCombo: '◆ Комбо (CPU + GPU)',
    typeCpu: '■ Только CPU',
    typeDgpu: '▲ Только dGPU',
    typeIgpu: '● Только iGPU',
    badgeCombo: '◆ Комбо',
    badgeCpu: '■ CPU',
    badgeDgpu: '▲ dGPU',
    badgeIgpu: '● iGPU',
    popHwTitle: 'Фильтр железа',
    popCpuLabel: 'Процессор (CPU)',
    popGpuModelLabel: 'Видеокарта (GPU)',
    popCpuCapTitle: 'Лимиты CPU',
    popGpuTuneTitle: 'Тюнинг GPU',
    popCondTitle: 'Условия теста и обслуживание',
    popBiosLabel: 'Режим питания (BIOS)',
    popPowerLabel: 'Источник питания',
    popPresetLabel: 'Пресет длительности',
    popTagLabel: 'Состояние / срок / модификации',
    popVerLabel: 'Версия бенчмарка',
    hintMedians: 'Медианы сгруппированы по модели, CPU, GPU и режиму питания · Общий балл (Combo) считается только по полным Комбо-прогонам.',
    hintMediansCpu: 'Режим «Только CPU»: медианы сгруппированы по модели, процессору и режиму питания.',
    hintRuns: 'Поставьте ☑ у любой строки для сравнения остальных в %, или жмите ▾ в заголовках для фильтров.',
    submitModalTitle: 'Как добавить свой ноутбук в таблицу',
    submitModalSub: 'Обезличенные результаты напрямую из MagicTray',
    submitStep1: 'Скачайте и запустите официальный релиз MagicTray (один портативный .exe, без установки).',
    submitStep2: 'Откройте «Мастер проверки → Шаг 5 (Бенчмарк CPU / GPU)» и пройдите «Полный Комбо» (или отдельный тест CPU / GPU).',
    submitStep3: 'Нажмите «🏆 В онлайн-таблицу ноутбуков…» внутри приложения — MagicTray сам подготовит обезличенный JSON и откроет форму отправки (нужен бесплатный аккаунт GitHub).',
    submitAlreadyHaveJson: 'Уже скопировали JSON? Открыть GitHub →',
    activeColFilters: 'Фильтры колонок:',
    emptyTitle: 'Станьте первым в таблице!',
    emptyBody: 'В таблице пока нет опубликованных замеров. Пройдите тест в MagicTray и отправьте обезличенный результат за 2 клика.',
    emptyStep1: 'Откройте MagicTray → Проверка ноутбука → Шаг 5 (Бенчмарк CPU / GPU).',
    emptyStep2: 'Запустите «Полный Комбо» (или отдельный тест CPU / GPU).',
    emptyStep3: 'Нажмите «🏆 В онлайн-таблицу ноутбуков…» — MagicTray подготовит обезличенный JSON и откроет готовую форму GitHub.',
    noMatchesTitle: 'Ничего не найдено',
    noMatchesBody: 'Попробуйте снять «Только сток», сбросить фильтры в заголовках или изменить поисковый запрос.',
    footerPrivacy: 'Все записи обезличены — без серийных номеров, имён Windows, путей, IP/MAC и имён ПК.',
    footerStarNote: '★ Поставьте MagicTray звезду на GitHub — это бесплатно и помогает развитию проекта.',
    footerContacts: 'Проект и контакты:',
    footerSupport: 'Поддержать:',
    linkEmail: 'Почта',
    supportCloudTips: '♥ CloudTips (РФ / СБП)',
    supportTributeWeb: '♥ Tribute Web',
    modalViewIssue: 'Открыть заявку GitHub',
    modalCopyLink: '🔗 Ссылка',
    linkCopied: 'Ссылка скопирована!',
    modalCopy: 'Скопировать сводку',
    copied: 'Скопировано!',
    secScores: 'Баллы бенчмарка',
    secCpu: 'Процессор (CPU)',
    secGpu: 'Видеокарта (GPU)',
    secHardware: 'Система и память',
    secConditions: 'Условия прогона',
    verifiedBadge: 'Проверен',
    unverifiedBadge: 'Одобрен вручную',
    runsCount: (n) => `${n} прог.`,
    runsAndAuthors: (r, a) => `${r} прог. · ${a} польз.`,
    showingCount: (shown, total) => shown === total ? `Прогонов: ${total}` : `Показано ${shown} из ${total} прогонов`,
    showingModelsCount: (models, matchedRuns, totalRuns) => matchedRuns === totalRuns
      ? `Моделей: ${models} (по ${totalRuns} прогонам)`
      : `Моделей: ${models} (по ${matchedRuns} из ${totalRuns} прогонов)`,
    groupMixedTuning: 'Сток + тюнинг',
    groupTunedOnly: 'С тюнингом',
    variousCount: (n) => `Разные (${n})`,
    showGroupRunsBtn: (n) => `Показать все ${n} прогонов →`,
    updatedAt: (d) => `Обновлено ${d}`,
    kpiVerifiedMini: (ver, manual) => (manual > 0 ? `✓ ${ver} пров. · ${manual} вручн.` : `✓ ${ver} пров.`),
    powerAc: '⚡ Сеть',
    powerBattery: '🔋 АКБ',
    ocStock: 'Сток',
    vramSharedShort: 'Общая (ОЗУ)',
    vramSharedBiosShort: (gb) => `Общая (BIOS ${gb} ГБ)`,
    vramDedicatedModal: (gb, vramType) => vramType ? `${gb} ГБ ${vramType} (выделенная)` : `${gb} ГБ (выделенная)`,
    vramSharedModal: (biosGb, sharedGb) => biosGb && sharedGb
      ? `До ${biosGb + sharedGb} ГБ (выдел. BIOS ${biosGb} ГБ + общ. ${sharedGb} ГБ)`
      : sharedGb
        ? `До ${sharedGb} ГБ (общая с ОЗУ, WDDM)`
        : biosGb
          ? `Общая с ОЗУ (BIOS ${biosGb} ГБ)`
          : 'Общая с ОЗУ',
    vramGb: (gb, vramType) => vramType ? `${gb} ГБ ${vramType}` : `${gb} ГБ VRAM`,
    dispInternal: 'Встроенный',
    dispExternal: 'Внешний',
    tags: {
      brand_new: 'Новый ноутбук',
      dust_cleaned: 'После чистки',
      repaste_cpu: 'Замена пасты / PTM7950',
      repaste_gpu: 'Замена пасты / PTM7950',
      stock_unserviced: 'Без обслуж.',
      age_lt_6m: 'До 6 мес.',
      age_6_12m: '6–12 мес.',
      age_1_2y: '1–2 года',
      age_2_3y: '2–3 года',
      age_3y_plus: '3+ года',
      undervolt: 'Андервольт',
      custom_power_limits: 'Лимиты TDP',
      cooling_pad: 'Подставка',
      thermal_mod: 'Жидкий металл / мод охлаждения',
    },
    labels: {
      combo: 'Общий балл (Combo)',
      sc: 'CPU Single-Core (SC)',
      mc: 'CPU Multi-Core (MC)',
      cpuScore: 'CPU итоговый',
      gpuScore: 'Балл GPU',
      cooling: 'Охлаждение (CPU → GPU)',
      coolingCombined: 'Охлаждение (CPU + GPU)',
      coolingWatts: 'Теплопакет (CPU + GPU)',
      coolingWattsPkgNote: 'общий пакет SoC/APU',
      coolingSingle: 'Охлаждение (частичное)',
      groupTuning: 'Тюнинг',
      coolDown: 'Остывание (20 с)',
      coolDownSplit: 'Остывание (CPU / GPU)',
      fanRpm: 'Обороты кулеров / ШИМ',
      cpuBaseGhz: 'Базовая частота CPU',
      warmupDrop: 'Спад на прогреве (справочно)',
      comboSoak: 'Совместно CPU + GPU',
      coolingMethod: 'Методика охлаждения',
      coolingMethodNote: 'Плавная шкала (80+ норма, 60–79 горячо, <60 перегрев/троттлинг): CPU → GPU объединяет раздельные тесты на полной мощности; CPU + GPU отражает совместный нагрев и БП; тесты одного чипа показаны серым и в медианы не идут.',
      coolingFlagsLabel: 'Замечания охлаждения',
      coolingFlagNames: {
        ac_drain: 'Разряд АКБ от сети (слабый БП)',
        fan_asymmetry: 'Асимметрия оборотов кулеров',
        fans_stopped: 'Кулеры не раскрутились под нагрузкой',
        gpu_tdr: 'Сброс видеодрайвера (TDR)',
        thermal_autostop: 'Автостоп по перегреву',
        vram_errors: 'Ошибки видеопамяти (VRAM)',
      },
      cpuStability: 'Стабильность CPU',
      gpuStability: 'Стабильность GPU',
      sampleBreakdown: 'Замеров в медиане (Комбо / CPU / GPU)',
      model: 'Модель ноутбука',
      family: 'Серия / семейство',
      author: 'Автор (GitHub)',
      cpu: 'Процессор',
      gpu: 'Видеокарта',
      vramCap: 'Видеопамять',
      ramFormFactor: 'Слоты / тип ОЗУ',
      panelInfo: 'Матрица (EDID / HDR)',
      supportedHz: 'Поддерживаемые Гц',
      storage: 'Накопители (ПЗУ)',
      biosVersion: 'Версия BIOS',
      batteryDesign: 'Ёмкость АКБ (паспорт)',
      wifi: 'Wi-Fi модуль',
      cpuTopology: 'Ядра / потоки CPU',
      vbsHvci: 'Целостность памяти (VBS)',
      vbsOn: 'Вкл',
      vbsOff: 'Выкл',
      spoilerHardware: 'Полный паспорт железа и системы',
      ram: 'ОЗУ',
      display: 'Экран',
      ssd: 'Накопитель',
      os: 'ОС',
      driver: 'Драйвер GPU',
      tempMedMax: 'Температура (мед / макс)',
      startTemp: 'Темп. старта',
      powerMedMax: 'Потребление (мед / макс)',
      clockMedMax: 'Частота (мед / макс)',
      efficiencyCpu: 'Эффективность (больше — лучше)',
      efficiencyGpu: 'Эффективность (больше — лучше)',
      effBaseTgp: 'мощность TGP',
      effBasePkg: 'мощность чипа SoC',
      effBaseGt: 'блок GT',
      pkgPowerNote: (w) => `чип целиком ${w} Вт`,
      onboardDgpu: 'Дискретная GPU на борту',
      onboardDgpuDisabled: 'отключена в тесте',
      onboardDgpuIdle: 'не участвовала в тесте',
      tgp: 'Лимит TGP (VBIOS)',
      vramTested: 'Стресс-проверка VRAM',
      powerSource: 'Источник питания',
      charger: 'Блок питания',
      batteryDrop: 'Разряд АКБ за тест',
      displayOut: 'Вывод экрана',
      bios: 'Режим BIOS',
      powerPlan: 'Схема питания Windows',
      igpuMode: 'Режим iGPU',
      igpuModes: { 'Power Saving': 'Экономия', Balanced: 'Баланс', 'Max Performance': 'Производительность' },
      turbo: 'Режим Turbo Boost',
      cpuCap: 'Лимиты CPU',
      gpuCap: 'Лимиты GPU',
      gpuOc: 'Тюнинг GPU',
      preset: 'Пресет / версия теста',
      tags: 'Состояние и модификации',
    },
  },
  zh: {
    title: 'MagicTray 笔记本性能排行榜',
    subtitle: '来自 Windows 笔记本的脱敏实测 CPU、GPU 与散热基准数据',
    btnDownload: '下载 MagicTray',
    btnStar: '★ 点赞 Star',
    btnSubmit: '🏆 提交成绩',
    btnRepo: 'GitHub 仓库',
    btnReset: '重置',
    btnColFilter: '▾ 筛选',
    kpiRuns: '总测试次数',
    kpiModels: '机型数量',
    kpiVerified: '已验证记录',
    kpiVerifiedSub: 'MagicTray 官方正式版',
    kpiLeaders: '综合榜首',
    kpiLeadersFallbackGpu: 'GPU 榜首',
    kpiLeadersFallbackCpu: 'CPU 榜首',
    kpiLeaderTip: '点击查看榜首机型详情',
    kpiTopCpu: 'CPU 多核榜首',
    kpiTopGpu: 'GPU 榜首',
    kpiEffCpu: 'CPU 能效',
    kpiEffGpu: 'GPU 能效',
    viewRuns: '全部记录',
    viewModels: '按机型汇总（中位数）',
    searchPlaceholder: '搜索机型、CPU、GPU、@作者、内存、硬盘...',
    filterBrand: '品牌',
    filterModel: '机型',
    filterGpu: '显卡',
    filterStockOnly: '仅默认频率',
    filterStockTip: '排除超频、降频与手动 CPU/GPU 限制，便于公平对比原厂模式',
    filterVerified: '✓ 仅看官方验证',
    filterVerifiedTip: '仅显示 MagicTray 官方正式版提交的记录',
    optAll: '全部',
    optAllModels: '全部机型',
    optAllCpus: '全部 CPU',
    optAllGpus: '全部 GPU',
    optAllBios: '全部模式',
    optAllTags: '全部标签',
    optAllVer: '全部版本',
    optAc: '⚡ 插电 (AC)',
    optBattery: '🔋 电池',
    optStock: '默认',
    optOc: '▲ 超频 (+)',
    optLimited: '▼ 降频 / ≤ 限频',
    optCpuUncapped: '无手动 CPU 限制',
    optCpuCapped: '有 CPU 限制',
    colLaptop: '机型、硬件与作者',
    colCombo: '综合分',
    colSc: 'CPU 单核',
    colMc: 'CPU 多核',
    colGpu: 'GPU 分数',
    colCooling: '散热评分',
    colConditions: '测试条件',
    colBuy: '购买',
    buyBtnDefault: '🛒 购买 ↗',
    effUnit: '分/W',
    effHigherBetter: '越高越好',
    effTipCpu: 'CPU 多核能效（每瓦得分）——越高越好',
    effTipDgpu: '独显能效（每瓦 TGP 得分）——越高越好',
    effTipIgpu: '核显能效（按整片 SoC 功耗计算，公平对比 Intel 与 AMD）——越高越好',
    colCompareTip: '勾选一行以百分比对比其余记录',
    comparingVs: (name) => `对比基准：${name}`,
    subCpuMetrics: 'GHz · W · °C · 分/W',
    subGpuMetrics: 'MHz · W · °C · 分/W',
    subCoolingMetrics: '0–100 · ⚡ W',
    popSortByTitle: '按此列指标排序',
    sortOptScore: '得分',
    sortOptClock: '频率',
    sortOptTemp: '温度 °C',
    sortOptPower: '功耗 W',
    sortOptEff: '⚡ 能效比',
    sortOptCoolScore: '❄ 散热评分 (0–100)',
    sortOptCoolWatts: '⚡ 双烤功耗 (W)',
    sortShortClockCpu: 'GHz',
    sortShortClockGpu: 'MHz',
    sortShortTemp: '°C',
    sortShortPower: 'W',
    sortShortEff: '分/W',
    sortShortCoolWatts: '⚡ W',
    coolWattsTipDgpu: (total, cpuW, gpuW) => `双烤持续总散热功耗：${total} W（CPU ${cpuW} + GPU ${gpuW} W）`,
    coolWattsTipIgpu: (total) => `整片 SoC/APU 持续散热功耗（CPU + 核显）：${total} W`,
    coolWattsTipSimple: (total) => `双烤持续总散热功耗：${total} W`,
    coolScopeSplit: 'CPU → GPU',
    coolScopeCombined: 'CPU + GPU',
    coolScopeCpu: '仅 CPU',
    coolScopeGpu: '仅 GPU',
    coolScopeSplitTip: 'CPU 与 GPU 依次满载分别测试',
    coolScopeCombinedTip: 'CPU 与 GPU 同步双烤（共同散热与整机供电）',
    coolScopeCpuTip: '仅测试了处理器 — 不计入综合散热中位数',
    coolScopeGpuTip: '仅测试了显卡 — 不计入综合散热中位数',
    popRunTypeTitle: '测试类型',
    optAllTypes: '全部类型',
    typeCombo: '◆ 组合 (CPU + GPU)',
    typeCpu: '■ 仅 CPU',
    typeDgpu: '▲ 仅 dGPU',
    typeIgpu: '● 仅 iGPU',
    badgeCombo: '◆ 组合',
    badgeCpu: '■ CPU',
    badgeDgpu: '▲ dGPU',
    badgeIgpu: '● iGPU',
    popHwTitle: '硬件筛选',
    popCpuLabel: '处理器 (CPU)',
    popGpuModelLabel: '显卡 (GPU)',
    popCpuCapTitle: 'CPU 限制',
    popGpuTuneTitle: 'GPU 调节',
    popCondTitle: '测试条件与维护状态',
    popBiosLabel: 'BIOS 性能模式',
    popPowerLabel: '供电来源',
    popPresetLabel: '测试时长预设',
    popTagLabel: '状态 / 年限 / 改装',
    popVerLabel: '基准版本',
    hintMedians: '中位数按机型、CPU、GPU 与电源模式分组 · 综合分仅统计完整的组合测试。',
    hintMediansCpu: '仅 CPU 模式：中位数按机型、CPU 与电源模式分组。',
    hintRuns: '勾选任意行 ☑ 即可百分比对比其他记录，点击表头 ▾ 可按条件筛选。',
    submitModalTitle: '如何提交您的笔记本成绩',
    submitModalSub: '直接来自 MagicTray 的脱敏实测结果',
    submitStep1: '下载并运行 MagicTray 官方正式版（绿色单文件 .exe，无需安装）。',
    submitStep2: '打开“笔记本验机 → 第 5 步（CPU / GPU 基准测试）”，运行“完整组合测试”（或单独 CPU / GPU 测试）。',
    submitStep3: '点击应用内的“🏆 提交到在线笔记本榜单…”——MagicTray 会自动生成脱敏 JSON 并打开发布页（需免费 GitHub 账号）。',
    submitAlreadyHaveJson: '已复制 JSON？打开 GitHub →',
    activeColFilters: '已启用的表头筛选：',
    emptyTitle: '成为榜单第一位提交者！',
    emptyBody: '目前还没有公开的测试记录。在 MagicTray 中完成基准测试，两步即可提交匿名成绩。',
    emptyStep1: '打开 MagicTray → 笔记本验机 → 第 5 步（CPU / GPU 基准测试）。',
    emptyStep2: '运行“完整组合测试”（或单独 CPU / GPU 测试）。',
    emptyStep3: '点击“🏆 提交至笔记本排行榜”，程序将生成脱敏 JSON 并自动填充 GitHub 表单。',
    noMatchesTitle: '没有符合条件的记录',
    noMatchesBody: '请尝试取消“仅默认频率”、清空表头筛选或更换关键词。',
    footerPrivacy: '所有记录均已脱敏 — 不包含序列号、Windows 用户名、路径、IP/MAC 地址或计算机名。',
    footerStarNote: '★ 在 GitHub 上为 MagicTray 点 Star —— 免费且有助于项目持续发展。',
    footerContacts: '项目与联系：',
    footerSupport: '支持作者：',
    linkEmail: '邮箱',
    supportCloudTips: '♥ CloudTips（俄罗斯）',
    supportTributeWeb: '♥ Tribute 网页版',
    modalViewIssue: '查看 GitHub 提交记录',
    modalCopyLink: '🔗 复制链接',
    linkCopied: '链接已复制！',
    modalCopy: '复制摘要',
    copied: '已复制！',
    secScores: '基准分数',
    secCpu: '处理器 (CPU)',
    secGpu: '显卡 (GPU)',
    secHardware: '系统硬件',
    secConditions: '测试条件',
    verifiedBadge: '已验证',
    unverifiedBadge: '人工审核',
    runsCount: (n) => `${n} 次测试`,
    runsAndAuthors: (r, a) => `${r} 次测试 · ${a} 位用户`,
    showingCount: (shown, total) => shown === total ? `共 ${total} 次测试` : `显示 ${shown} / ${total} 次测试`,
    showingModelsCount: (models, matchedRuns, totalRuns) => matchedRuns === totalRuns
      ? `${models} 个配置（基于 ${totalRuns} 次测试）`
      : `${models} 个配置（基于 ${matchedRuns} / ${totalRuns} 次测试）`,
    groupMixedTuning: '默认 + 调优',
    groupTunedOnly: '已调优',
    variousCount: (n) => `多种 (${n})`,
    showGroupRunsBtn: (n) => `查看全部 ${n} 次测试 →`,
    updatedAt: (d) => `更新于 ${d}`,
    kpiVerifiedMini: (ver, manual) => (manual > 0 ? `✓ ${ver} 已验证 · ${manual} 人工` : `✓ ${ver} 已验证`),
    powerAc: '⚡ 插电',
    powerBattery: '🔋 电池',
    ocStock: '默认',
    vramSharedShort: '共享内存',
    vramSharedBiosShort: (gb) => `共享内存 (BIOS ${gb} GB)`,
    vramDedicatedModal: (gb, vramType) => vramType ? `${gb} GB ${vramType}（独立显存）` : `${gb} GB（独立显存）`,
    vramSharedModal: (biosGb, sharedGb) => biosGb && sharedGb
      ? `最高 ${biosGb + sharedGb} GB（BIOS ${biosGb} GB + 共享 ${sharedGb} GB）`
      : sharedGb
        ? `最高 ${sharedGb} GB（共享系统内存，WDDM）`
        : biosGb
          ? `共享内存（BIOS ${biosGb} GB）`
          : '共享系统内存',
    vramGb: (gb, vramType) => vramType ? `${gb} GB ${vramType}` : `${gb} GB 显存`,
    dispInternal: '内置',
    dispExternal: '外接',
    tags: {
      brand_new: '全新机器',
      dust_cleaned: '刚清灰',
      repaste_cpu: '已换硅脂 / 相变片',
      repaste_gpu: '已换硅脂 / 相变片',
      stock_unserviced: '长期未清灰',
      age_lt_6m: '6 个月内',
      age_6_12m: '6–12 个月',
      age_1_2y: '1–2 年',
      age_2_3y: '2–3 年',
      age_3y_plus: '3 年以上',
      undervolt: '降压',
      custom_power_limits: '自定义功耗墙',
      cooling_pad: '散热底座',
      thermal_mod: '液金 / 散热改装',
    },
    labels: {
      combo: '综合分 (Combo)',
      sc: 'CPU 单核 (SC)',
      mc: 'CPU 多核 (MC)',
      cpuScore: 'CPU 综合分',
      gpuScore: 'GPU 分数',
      cooling: '散热评分 (CPU → GPU)',
      coolingCombined: '散热评分 (CPU + GPU)',
      coolingWatts: '双烤功耗 (CPU + GPU)',
      coolingWattsPkgNote: '整片 SoC/APU 功耗',
      coolingSingle: '散热评分（单芯片）',
      groupTuning: '调优状态',
      coolDown: '降温幅度 (20秒)',
      coolDownSplit: '降温幅度 (CPU / GPU)',
      fanRpm: '风扇峰值转速 / PWM',
      cpuBaseGhz: 'CPU 基准频率',
      warmupDrop: '预热期变化（仅参考）',
      comboSoak: '双烤 CPU + GPU 实测',
      coolingMethod: '散热评分说明',
      coolingMethodNote: '平滑评分（80+ 优秀，60–79 偏热，<60 过热/降频）：CPU → GPU 统计依次单烤结果，CPU + GPU 统计同步双烤，单芯片测试显示为灰色且不计入中位数。',
      coolingFlagsLabel: '散热异常标记',
      coolingFlagNames: {
        ac_drain: '插电时电池掉电（电源不足）',
        fan_asymmetry: '双风扇转速失衡',
        fans_stopped: '高负载下风扇未拉升',
        gpu_tdr: '显卡驱动重置 (TDR)',
        thermal_autostop: '过热保护自动停止',
        vram_errors: '显存校验错误 (VRAM)',
      },
      cpuStability: 'CPU 稳定性',
      gpuStability: 'GPU 稳定性',
      sampleBreakdown: '中位数样本（组合 / CPU / GPU）',
      model: '笔记本型号',
      family: '系列',
      author: '提交者 (GitHub)',
      cpu: '处理器',
      gpu: '显卡',
      vramCap: '显存容量',
      ram: '内存',
      ramFormFactor: '内存形态 / 插槽',
      display: '屏幕',
      panelInfo: '面板 (EDID / HDR)',
      supportedHz: '支持刷新率',
      storage: '存储 (SSD)',
      biosVersion: 'BIOS 版本',
      batteryDesign: '电池设计容量',
      wifi: 'Wi-Fi 网卡',
      cpuTopology: 'CPU 核心 / 线程',
      vbsHvci: '内存完整性 (VBS/HVCI)',
      vbsOn: '开启',
      vbsOff: '关闭',
      spoilerHardware: '完整硬件与系统规格',
      ssd: '硬盘',
      os: '操作系统',
      driver: '显卡驱动',
      tempMedMax: '温度（中位 / 峰值）',
      startTemp: '起始温度',
      powerMedMax: '功耗（中位 / 峰值）',
      clockMedMax: '频率（中位 / 峰值）',
      efficiencyCpu: '能效比（越高越好）',
      efficiencyGpu: '能效比（越高越好）',
      effBaseTgp: '整卡 TGP',
      effBasePkg: '整片 SoC 功耗',
      effBaseGt: '仅 GT 模块',
      pkgPowerNote: (w) => `整片 ${w} W`,
      onboardDgpu: '板载独立显卡',
      onboardDgpuDisabled: '测试时已禁用',
      onboardDgpuIdle: '未参与测试',
      tgp: 'VBIOS 功耗墙',
      vramTested: '显存压力校验',
      powerSource: '供电模式',
      charger: '电源适配器',
      batteryDrop: '测试耗电',
      displayOut: '显示输出',
      bios: 'BIOS 模式',
      powerPlan: 'Windows 电源计划',
      igpuMode: '核显电源模式',
      igpuModes: { 'Power Saving': '节能', Balanced: '平衡', 'Max Performance': '高性能' },
      turbo: 'CPU 睿频模式',
      cpuCap: 'CPU 限制',
      gpuCap: 'GPU 限制',
      gpuOc: 'GPU 调节',
      preset: '预设 / 基准版本',
      tags: '状态与改装标签',
    },
  },
};

const TAG_CLASS_MAP = {
  brand_new: 'pill-teal',
  dust_cleaned: 'pill-teal',
  repaste_cpu: 'pill-teal',
  repaste_gpu: 'pill-teal',
  stock_unserviced: 'pill-amber',
  age_lt_6m: 'pill-indigo',
  age_6_12m: 'pill-indigo',
  age_1_2y: 'pill-indigo',
  age_2_3y: 'pill-indigo',
  age_3y_plus: 'pill-indigo',
  undervolt: 'pill-purple',
  custom_power_limits: 'pill-purple',
  cooling_pad: 'pill-muted',
  thermal_mod: 'pill-purple',
};

const state = {
  entries: [],
  buyLinks: {},
  leaderEntry: null,
  modelCatalog: {},
  quadLeaders: { cpu: null, gpu: null, effCpu: null, effGpu: null },
  updatedAt: null,
  lang: detectInitialLang(),
  theme: localStorage.getItem('mt_lb_theme') || (window.matchMedia('(prefers-color-scheme: light)').matches ? 'light' : 'dark'),
  view: 'runs',
  stockOnlyByView: { runs: false, models: true },
  sortKey: 'comboScore',
  sortDir: 'desc',
  selectedItem: null,
  compareKey: null,
  customSlice: null, // { label: string, ids: Set<string> } when jumping from a median's "Various (N)" chip
  colFilters: {
    runType: 'all',
    cpu: 'all',
    gpuModel: 'all',
    cpuCap: 'all',
    gpuTune: 'all',
    bios: 'all',
    power: 'all',
    preset: 'all',
    tags: [],
    ver: 'all',
  },
  openPopover: null,
};

const CPU_SORT_KEYS = new Set(['cpuMultiScore', 'cpuMedianGhz', 'cpuMedianC', 'cpuAvgW', 'cpuEff']);
const GPU_SORT_KEYS = new Set(['gpuScore', 'gpuMedianMhz', 'gpuMedianC', 'gpuAvgW', 'gpuEff']);
const COOLING_SORT_KEYS = new Set(['coolingScore', 'comboTotalW']);

function inferLaptopDgpuVramType(gpuName) {
  if (!gpuName || typeof gpuName !== 'string') return null;
  if (/\bRTX\s*50(?:60|70|80|90)\b/i.test(gpuName)) return 'GDDR7';
  if (/\bRTX\s*(?:20(?:50|60|70|80)|30(?:50|60|70|80)|40(?:50|60|70|80|90))\b/i.test(gpuName)
      || /\bRX\s*[67]\d{3}[MS]\b/i.test(gpuName)
      || /\bArc\s+A\d{3}M\b/i.test(gpuName)) {
    return 'GDDR6';
  }
  return null;
}

function computeSustainedCombinedWatts(row) {
  if (!row) return null;
  if (row._isGroup) {
    return typeof row.comboTotalW === 'number' && Number.isFinite(row.comboTotalW) && row.comboTotalW >= 1
      ? row.comboTotalW
      : null;
  }
  const hasCpu = typeof row.comboCpuAvgW === 'number' && Number.isFinite(row.comboCpuAvgW) && row.comboCpuAvgW >= 1;
  const hasGpu = typeof row.comboGpuAvgW === 'number' && Number.isFinite(row.comboGpuAvgW) && row.comboGpuAvgW >= 1;
  if (row.gpuType === 'dGPU') {
    return hasCpu && hasGpu ? Math.round((row.comboCpuAvgW + row.comboGpuAvgW) * 10) / 10 : null;
  }
  if (row.gpuType === 'iGPU') {
    if (!hasCpu) return null;
    const total = hasGpu ? Math.max(row.comboCpuAvgW, row.comboGpuAvgW) : row.comboCpuAvgW;
    return Math.round(total * 10) / 10;
  }
  return null;
}

function resolveEffectiveCoolingScope(row) {
  if (!row) return null;
  if (row.coolingScope === 'split' || row.coolingScope === 'combined' || row.coolingScope === 'cpu' || row.coolingScope === 'gpu') {
    return row.coolingScope;
  }
  const hasCpuMc = (row.cpuMultiScore || 0) > 0;
  const hasGpu = (row.gpuScore || 0) > 0;
  const hasCool = row.coolingScore !== null && row.coolingScore !== undefined;
  const hasComb = row.combinedCoolingScore !== null && row.combinedCoolingScore !== undefined;
  if (hasCpuMc && hasGpu && hasCool) return 'split';
  if (hasComb) return 'combined';
  if (hasCpuMc && hasCool) return 'cpu';
  if (hasGpu && hasCool) return 'gpu';
  return null;
}

function getCombinedCoolingValue(row) {
  if (!row) return null;
  if (row.combinedCoolingScore !== null && row.combinedCoolingScore !== undefined) return row.combinedCoolingScore;
  return resolveEffectiveCoolingScope(row) === 'combined' && row.coolingScore !== null && row.coolingScore !== undefined
    ? row.coolingScore
    : null;
}

function getSplitCoolingValue(row) {
  if (!row) return null;
  const scope = resolveEffectiveCoolingScope(row);
  if (scope === 'split' && row.coolingScore !== null && row.coolingScore !== undefined) return row.coolingScore;
  return null;
}

function isSingleChipCooling(row) {
  const scope = resolveEffectiveCoolingScope(row);
  return scope === 'cpu' || scope === 'gpu';
}

function getCoolingScopeMeta(scope, tr) {
  switch (scope) {
    case 'split': return { label: tr.coolScopeSplit, tip: tr.coolScopeSplitTip };
    case 'combined': return { label: tr.coolScopeCombined, tip: tr.coolScopeCombinedTip };
    case 'cpu': return { label: tr.coolScopeCpu, tip: tr.coolScopeCpuTip };
    case 'gpu': return { label: tr.coolScopeGpu, tip: tr.coolScopeGpuTip };
    default: return { label: '', tip: '' };
  }
}

function computeCpuEff(row) {
  if (!row || !(row.cpuMultiScore > 0) || !(row.cpuAvgW >= 1)) return null;
  return Math.round((row.cpuMultiScore / row.cpuAvgW) * 10) / 10;
}

function getEffectiveGpuWattsForEff(row) {
  if (!row) return { watts: null, base: null };
  if (row.gpuType === 'dGPU') {
    return row.gpuAvgW >= 1 ? { watts: row.gpuAvgW, base: 'tgp' } : { watts: null, base: null };
  }
  if (row.gpuPkgW >= 1) return { watts: row.gpuPkgW, base: 'pkg' };
  if (row.gpuAvgW >= 1) {
    const isIntel = /\bintel\b|\barc\b|\biris\b|\buhd\b/i.test(row.gpu || '');
    return { watts: row.gpuAvgW, base: isIntel ? 'gt' : 'pkg' };
  }
  return { watts: null, base: null };
}

function computeGpuEff(row) {
  if (!row || !(row.gpuScore > 0)) return null;
  const { watts } = getEffectiveGpuWattsForEff(row);
  if (!(watts >= 1)) return null;
  return Math.round((row.gpuScore / watts) * 10) / 10;
}

function fmtEffValue(val) {
  if (val === null || val === undefined || !(val > 0)) return null;
  const num = val >= 10 ? String(Math.round(val)) : fmtDec(val, 1);
  return `${num} ${t().effUnit}`;
}

function hasAnyBuyLinks() {
  return Object.keys(state.buyLinks).length > 0;
}

function resolveBuyLink(row) {
  if (!row || !hasAnyBuyLinks()) return null;
  const candidates = [row.laptopModel, row.systemFamily]
    .filter((x) => typeof x === 'string' && x.trim().length > 0)
    .map((x) => x.trim().toLowerCase());
  for (const k of candidates) {
    const entry = state.buyLinks[k];
    if (entry && typeof entry.url === 'string' && /^https?:\/\//i.test(entry.url)) {
      return entry;
    }
  }
  return null;
}

function detectInitialLang() {
  const saved = localStorage.getItem('mt_lb_lang');
  if (saved && I18N[saved]) return saved;
  const nav = (navigator.language || 'en').toLowerCase();
  if (nav.startsWith('ru') || nav.startsWith('uk') || nav.startsWith('be')) return 'ru';
  if (nav.startsWith('zh')) return 'zh';
  return 'en';
}

function t() {
  return I18N[state.lang] || I18N.en;
}

function fmtNum(v) {
  if (v === null || v === undefined || Number.isNaN(v)) return '—';
  const loc = state.lang === 'ru' ? 'ru-RU' : state.lang === 'zh' ? 'zh-CN' : 'en-US';
  return Math.round(v).toLocaleString(loc).replace(/\u00A0/g, '\u202F');
}

function fmtDec(v, digits = 1) {
  if (v === null || v === undefined || Number.isNaN(v)) return '—';
  return Number(v).toFixed(digits);
}

function fmtDate(iso) {
  if (!iso) return '—';
  const d = new Date(iso);
  if (Number.isNaN(d.getTime())) return '—';
  const loc = state.lang === 'ru' ? 'ru-RU' : state.lang === 'zh' ? 'zh-CN' : 'en-US';
  return d.toLocaleDateString(loc, { year: 'numeric', month: 'short', day: 'numeric' });
}

function median(values, decimals = 0) {
  const nums = values.filter((v) => typeof v === 'number' && Number.isFinite(v)).sort((a, b) => a - b);
  if (nums.length === 0) return null;
  const mid = Math.floor(nums.length / 2);
  const raw = nums.length % 2 === 1 ? nums[mid] : (nums[mid - 1] + nums[mid]) / 2;
  const factor = 10 ** decimals;
  return Math.round(raw * factor) / factor;
}

function el(tag, className, text) {
  const node = document.createElement(tag);
  if (className) node.className = className;
  if (text !== undefined && text !== null) node.textContent = String(text);
  return node;
}

function applyTheme() {
  document.documentElement.setAttribute('data-theme', state.theme);
  const btn = document.getElementById('btnTheme');
  if (btn) btn.textContent = state.theme === 'dark' ? '☀️' : '🌙';
}

function applyTranslations() {
  const tr = t();
  document.documentElement.lang = state.lang;
  document.title = tr.title;
  document.querySelectorAll('[data-i18n]').forEach((node) => {
    const key = node.getAttribute('data-i18n');
    if (key && typeof tr[key] === 'string') node.textContent = tr[key];
  });
  document.querySelectorAll('[data-i18n-placeholder]').forEach((node) => {
    const key = node.getAttribute('data-i18n-placeholder');
    if (key && typeof tr[key] === 'string') node.setAttribute('placeholder', tr[key]);
  });
  document.querySelectorAll('[data-i18n-title]').forEach((node) => {
    const key = node.getAttribute('data-i18n-title');
    if (key && typeof tr[key] === 'string') node.setAttribute('title', tr[key]);
  });
  document.querySelectorAll('.lang-btn').forEach((btn) => {
    btn.classList.toggle('active', btn.getAttribute('data-lang') === state.lang);
  });
  const lblStock = document.getElementById('lblStockOnly');
  if (lblStock) lblStock.title = tr.filterStockTip;
  const lblVer = document.getElementById('lblVerifiedOnly');
  if (lblVer) lblVer.title = tr.filterVerifiedTip;
}

function coolingPillClass(score) {
  if (score === null || score === undefined) return 'pill-muted';
  if (score >= 80) return 'pill-green';
  if (score >= 60) return 'pill-amber';
  return 'pill-red';
}

const BRAND_RULES = [
  ['HONOR', /\b(honor|magicbook|dra-|drb-|fri-|fmi-|mra-|brn-|bri-|nmh-|hyl-|xwc-)\b/i],
  ['Huawei', /\b(huawei|matebook)\b/i],
  ['ASUS', /\b(asus|rog|zephyrus|strix|tuf|zenbook|vivobook|proart)\b/i],
  ['Lenovo', /\b(lenovo|legion|thinkpad|thinkbook|ideapad|yoga|loq)\b/i],
  ['MSI', /\b(msi|katana|raider|stealth|vector|titan|cyborg|prestige|modern|thin)\b/i],
  ['Acer', /\b(acer|predator|helios|nitro|swift|aspire|travelmate)\b/i],
  ['HP', /\b(hp|hewlett|omen|victus|spectre|envy|pavilion|elitebook|probook|zbook)\b/i],
  ['Dell', /\b(dell|alienware|xps|inspiron|latitude|vostro|precision)\b/i],
  ['Gigabyte', /\b(gigabyte|aorus|aero)\b/i],
  ['Razer', /\b(razer|blade)\b/i],
  ['Samsung', /\b(samsung|galaxy\s*book)\b/i],
  ['Microsoft', /\b(microsoft|surface)\b/i],
  ['Xiaomi', /\b(xiaomi|redmibook|mi\s+notebook)\b/i],
  ['Thunderobot', /\b(thunderobot|machenike|mechrevo)\b/i],
  ['Colorful', /\b(colorful|evol)\b/i],
  ['Hasee', /\bhasee\b/i],
  ['Framework', /\bframework\b/i],
  ['Clevo / Tongfang', /\b(clevo|tongfang|xmg|schenker|eluktronics)\b/i],
];

function extractBrand(entry) {
  const combined = `${entry.systemFamily || ''} ${entry.laptopModel || ''}`.trim();
  if (!combined) return 'Other';
  for (const [brand, re] of BRAND_RULES) {
    if (re.test(combined)) return brand;
  }
  const firstToken = combined.split(/[\s\-_/()]+/).find((w) => w.length >= 2 && !/^(default|string|to|be|filled|by|oem|unknown|system|product|laptop|notebook|series|model|pc|standard)$/i.test(w));
  return firstToken || 'Other';
}

function extractLaptopDiagonalClass(entry) {
  const dispOut = (entry?.displayOutput || '').trim().toLowerCase();
  if (dispOut.startsWith('external')) return '';
  const panelInfo = entry?.panelInfo || '';
  const m = String(panelInfo).match(/(\d{1,2}(?:\.\d)?)\s*"/);
  if (!m) return '';
  const inches = Number.parseFloat(m[1]);
  if (!Number.isFinite(inches) || inches < 10 || inches > 18.5) return '';
  if (inches <= 12.6) return `${Math.round(inches)}"`;
  if (inches <= 13.7) return '13"';
  if (inches <= 14.7) return '14"';
  if (inches <= 15.7) return '15"';
  if (inches <= 16.6) return '16"';
  if (inches <= 17.6) return '17"';
  return '18"';
}

function getModelFilterKey(entry) {
  const m = (entry?.laptopModel || '').trim();
  if (!m) return '';
  const diag = extractLaptopDiagonalClass(entry);
  if (!diag) return m;
  const num = diag.replace('"', '');
  const alreadyHasDiag = new RegExp(`\\b${num}(?:\\.\\d)?\\s*"|\\b${num}\\b`).test(m);
  return alreadyHasDiag ? m : `${m} ${diag}`;
}

function cleanDisplaySystemFamily(val) {
  return String(val || '')
    .replace(/\s*\[(?:device|user|redacted|id)\]\s*/gi, ' ')
    .replace(/\s+/g, ' ')
    .trim();
}

function extractModelCpuTier(cpuName) {
  const src = String(cpuName || '').toUpperCase().replace(/UITRA/g, 'ULTRA');
  if (/\bULTRA\s*X?\s*9\b/.test(src)) return 'u9';
  if (/\bULTRA\s*X?\s*7\b/.test(src)) return 'u7';
  if (/\bULTRA\s*X?\s*5\b/.test(src)) return 'u5';
  if (/\bRYZEN(?:\s+AI)?\s*9\b|\bR9\b/.test(src)) return 'r9';
  if (/\bRYZEN(?:\s+AI)?\s*7\b|\bR7\b/.test(src)) return 'r7';
  if (/\bRYZEN(?:\s+AI)?\s*5\b|\bR5\b/.test(src)) return 'r5';
  if (/\bRYZEN(?:\s+AI)?\s*3\b|\bR3\b/.test(src)) return 'r3';
  if (/\bI9\b|\bCORE\s*(?:\(TM\)\s*)?9\b/.test(src)) return 'i9';
  if (/\bI7\b|\bCORE\s*(?:\(TM\)\s*)?7\b/.test(src)) return 'i7';
  if (/\bI5\b|\bCORE\s*(?:\(TM\)\s*)?5\b/.test(src)) return 'i5';
  if (/\bI3\b|\bCORE\s*(?:\(TM\)\s*)?3\b/.test(src)) return 'i3';
  return '';
}

function lookupMarketingModelName(row) {
  const catalog = state.modelCatalog;
  if (!catalog || typeof catalog !== 'object') return null;
  const rawKey = (row?.laptopModel || '').trim().toLowerCase();
  if (!rawKey) return null;
  const hasDgpu = row?.gpuType === 'dGPU'
    || Boolean(row?.onboardDgpu)
    || Boolean(row?._isGroup && row?._onboardDgpuCommon);
  const gpuTag = hasDgpu ? 'dgpu' : 'igpu';
  const cpuTier = extractModelCpuTier(row?.cpu);
  const hit = (cpuTier ? catalog[`${rawKey}|${gpuTag}|${cpuTier}`] : null)
    || catalog[`${rawKey}|${gpuTag}`]
    || catalog[rawKey];
  return typeof hit === 'string' && hit.trim() ? hit.trim() : null;
}

function formatDisplayModelName(row) {
  const rawModel = (row?.laptopModel || '').trim();
  const marketing = lookupMarketingModelName(row);
  if (marketing) {
    const shortCode = rawModel.replace(/^(?:honor|huawei)\s+/i, '').trim() || rawModel;
    if (shortCode && !marketing.toLowerCase().includes(shortCode.toLowerCase())) {
      return `${marketing} (${shortCode})`;
    }
    return marketing;
  }
  const fam = cleanDisplaySystemFamily(row?.systemFamily);
  const diag = extractLaptopDiagonalClass(row);
  if (fam && !rawModel.toLowerCase().includes(fam.toLowerCase())) {
    if (diag) {
      const num = diag.replace('"', '');
      const hasDiag = new RegExp(`\\b${num}(?:\\.\\d)?\\s*"|\\b${num}\\b`).test(`${fam} ${rawModel}`);
      if (!hasDiag) return `${fam} ${diag} (${rawModel})`;
    }
    return `${fam} (${rawModel})`;
  }
  return getModelFilterKey(row);
}

function appendDisplayModelName(container, displayModel) {
  const str = String(displayModel || '');
  // Keep short board/model codes in trailing parentheses (e.g. "(DRB-P)", "(FRI-HXX)") intact without hyphen breaks.
  const m = str.match(/^(.*?)(\s+\([^\s()]{2,18}\))$/);
  if (m && m[1].trim().length > 0) {
    container.appendChild(document.createTextNode(`${m[1]} `));
    container.appendChild(el('span', 'model-code-nowrap', m[2].trim()));
  } else {
    container.appendChild(document.createTextNode(str));
  }
}

function formatDisplayCpuName(cpuName) {
  if (!cpuName) return '';
  return String(cpuName)
    .replace(/\s+(?:w\/|with)\s+(?:Radeon|AMD\s+Radeon|Vega|Intel\s+(?:UHD|Iris|Arc))[\s\S]*$/i, '')
    .replace(/\s+/g, ' ')
    .trim();
}

function isCpuCapped(e) {
  const turbo = (e.cpuTurboMode || '').trim();
  const turboDisabled = /^(?:disabled|off)$/i.test(turbo) || /откл|выкл|禁用/i.test(turbo);
  return (e.cpuMaxMhz && e.cpuMaxMhz > 0)
    || (e.cpuMaxPercent && e.cpuMaxPercent > 0 && e.cpuMaxPercent < 100)
    || turboDisabled
    || (e.cpuEppPercent !== null && e.cpuEppPercent !== undefined && e.cpuEppPercent >= 65);
}

function collapseDisplayTags(tags) {
  if (!Array.isArray(tags) || tags.length === 0) return [];
  const out = [];
  let emittedRepaste = false;
  for (const tg of tags) {
    if (tg === 'repaste_cpu' || tg === 'repaste_gpu') {
      if (!emittedRepaste) {
        out.push('repaste_cpu');
        emittedRepaste = true;
      }
      continue;
    }
    out.push(tg);
  }
  return out;
}

function hasTuningTag(e) {
  if (!Array.isArray(e.tags)) return false;
  return e.tags.some((tg) => tg === 'undervolt' || tg === 'custom_power_limits' || tg === 'thermal_mod');
}

function classifyGpuTuning(e) {
  const core = e.gpuCoreOffsetMhz || 0;
  const mem = e.gpuMemOffsetMhz || 0;
  const pos = core > 0 || mem > 0 || (e.ocEnabled && core === 0 && mem === 0);
  const neg = !pos && (core < 0 || mem < 0);
  const cap = e.gpuClockLimitMhz && e.gpuClockLimitMhz > 0;
  if (pos) return 'oc';
  if (neg || cap) return 'limited';
  return 'stock';
}

function isPureStock(e) {
  return classifyGpuTuning(e) === 'stock' && !isCpuCapped(e) && !hasTuningTag(e);
}

function getCpuBrandClass(cpuName) {
  const s = (cpuName || '').toLowerCase();
  if (/amd|ryzen|athlon|epyc|threadripper/.test(s)) return 'brand-amd';
  if (/intel|core|xeon|celeron|pentium/.test(s)) return 'brand-intel';
  return '';
}

function getGpuBrandClass(gpuName, gpuType) {
  const s = (gpuName || '').toLowerCase();
  if (/nvidia|geforce|rtx|gtx|quadro/.test(s)) return 'brand-nvidia';
  if (/amd|radeon|\brx\b/.test(s)) return 'brand-amd';
  if (/intel|arc|iris|uhd/.test(s)) return 'brand-intel';
  return gpuType === 'iGPU' ? 'accent-amber' : 'accent-purple';
}

function fmtSignedOffset(core, mem) {
  const f = (v) => (v > 0 ? `+${v}` : String(v));
  return `${f(core)}/${f(mem)} MHz`;
}

function formatDisplayOutput(raw) {
  if (!raw || typeof raw !== 'string') return '';
  const tr = t();
  return raw
    .split(' + ')
    .map((seg) => seg.trim()
      .replace(/\bInternal\b/gi, tr.dispInternal)
      .replace(/\bExternal\b/gi, tr.dispExternal))
    .filter(Boolean)
    .join(' + ');
}

function formatGpuTuningLabel(e) {
  const core = e.gpuCoreOffsetMhz || 0;
  const mem = e.gpuMemOffsetMhz || 0;
  const cap = e.gpuClockLimitMhz || 0;
  const parts = [];
  if (core !== 0 || mem !== 0) {
    const negOnly = core <= 0 && mem <= 0;
    parts.push({ text: `${negOnly ? '▼' : '▲'} GPU ${fmtSignedOffset(core, mem)}`, cls: negOnly ? 'pill-amber' : 'pill-purple' });
  } else if (e.ocEnabled) {
    parts.push({ text: '▲ GPU OC', cls: 'pill-purple' });
  }
  if (cap > 0) {
    parts.push({ text: `GPU ≤${cap} MHz`, cls: 'pill-amber' });
  }
  return parts;
}

function populateTopSelects() {
  const tr = t();
  const selBrand = document.getElementById('selBrand');
  const selModel = document.getElementById('selModel');
  if (!selBrand || !selModel) return;

  const prevBrand = selBrand.value || 'all';
  const brandCounts = new Map();
  for (const e of state.entries) {
    const b = extractBrand(e);
    brandCounts.set(b, (brandCounts.get(b) || 0) + 1);
  }
  const brands = Array.from(brandCounts.keys()).sort((a, b) => (a === 'Other' ? 1 : b === 'Other' ? -1 : a.localeCompare(b)));
  selBrand.replaceChildren(el('option', '', tr.optAll));
  selBrand.firstChild.value = 'all';
  for (const b of brands) {
    const opt = el('option', '', `${b} (${brandCounts.get(b)})`);
    opt.value = b;
    selBrand.appendChild(opt);
  }
  selBrand.value = brands.includes(prevBrand) ? prevBrand : 'all';

  const curBrand = selBrand.value;
  const prevModel = selModel.value || 'all';
  const modelCounts = new Map();
  const modelLabels = new Map();
  for (const e of state.entries) {
    if (curBrand !== 'all' && extractBrand(e) !== curBrand) continue;
    const m = getModelFilterKey(e);
    if (m) {
      modelCounts.set(m, (modelCounts.get(m) || 0) + 1);
      const disp = formatDisplayModelName(e);
      if (disp && (!modelLabels.has(m) || disp.length > modelLabels.get(m).length)) {
        modelLabels.set(m, disp);
      }
    }
  }
  const models = Array.from(modelCounts.keys()).sort((a, b) => (modelLabels.get(a) || a).localeCompare(modelLabels.get(b) || b));
  selModel.replaceChildren(el('option', '', tr.optAllModels));
  selModel.firstChild.value = 'all';
  for (const m of models) {
    const opt = el('option', '', `${modelLabels.get(m) || m} (${modelCounts.get(m)})`);
    opt.value = m;
    selModel.appendChild(opt);
  }
  selModel.value = models.includes(prevModel) ? prevModel : 'all';

  // Global benchmark version selector: hidden while only 1 version exists, auto-appears on >= 2 versions.
  const wrapVer = document.getElementById('wrapBenchVer');
  const selVer = document.getElementById('selBenchVer');
  if (wrapVer && selVer) {
    const vers = Array.from(new Set(state.entries.map((e) => e.benchVersion ? String(e.benchVersion) : '').filter(Boolean)))
      .sort((a, b) => Number(b) - Number(a));
    if (vers.length >= 2) {
      const prevVer = state.colFilters.ver || 'all';
      selVer.replaceChildren(el('option', '', tr.optAllVer));
      selVer.firstChild.value = 'all';
      for (const v of vers) {
        const opt = el('option', '', `v${v}`);
        opt.value = v;
        selVer.appendChild(opt);
      }
      selVer.value = vers.includes(prevVer) ? prevVer : 'all';
      wrapVer.classList.remove('hidden');
    } else {
      wrapVer.classList.add('hidden');
      state.colFilters.ver = 'all';
    }
  }
}

function isStrictComboRun(e) {
  return e.comboScore > 0 && e.cpuSingleScore > 0 && e.cpuMultiScore > 0 && e.gpuScore > 0;
}

function classifyRunType(e) {
  const hasGpu = e.gpuScore > 0;
  if (isStrictComboRun(e)) return 'combo';
  const scope = resolveEffectiveCoolingScope(e);
  if (scope === 'split' || scope === 'combined') return 'combo';
  if (hasGpu) return e.gpuType === 'iGPU' ? 'igpu' : 'dgpu';
  return 'cpu';
}

function getRowCompareKey(row) {
  if (row._isGroup) return `grp:${row._groupKey}`;
  return `run:${row.id || [row.laptopModel, row.submittedAt, row.comboScore, row.cpuMultiScore, row.gpuScore, row.submitter].join('|')}`;
}

function getFilteredEntries() {
  const q = (document.getElementById('inpSearch')?.value || '').trim().toLowerCase();
  const brand = document.getElementById('selBrand')?.value || 'all';
  const model = document.getElementById('selModel')?.value || 'all';
  const gpuType = document.getElementById('selGpuType')?.value || 'all';
  const stockOnly = Boolean(document.getElementById('chkStockOnly')?.checked);
  const verifiedOnly = Boolean(document.getElementById('chkVerifiedOnly')?.checked);
  const cf = state.colFilters;

  return state.entries.filter((e) => {
    if (state.customSlice && !state.customSlice.ids.has(e.id)) return false;
    if (brand !== 'all' && extractBrand(e) !== brand) return false;
    if (model !== 'all' && getModelFilterKey(e) !== model) return false;
    if (gpuType !== 'all' && e.gpuType !== gpuType) return false;
    if (stockOnly && !isPureStock(e)) return false;
    if (verifiedOnly && !e.verified) return false;
    if (cf.runType !== 'all' && classifyRunType(e) !== cf.runType) return false;
    if (cf.cpu !== 'all' && e.cpu !== cf.cpu) return false;
    if (cf.gpuModel !== 'all' && e.gpu !== cf.gpuModel) return false;
    if (cf.cpuCap === 'uncapped' && isCpuCapped(e)) return false;
    if (cf.cpuCap === 'capped' && !isCpuCapped(e)) return false;
    if (cf.gpuTune !== 'all' && classifyGpuTuning(e) !== cf.gpuTune) return false;
    if (cf.bios !== 'all' && (e.biosMode || '') !== cf.bios) return false;
    if (cf.power !== 'all' && (e.powerSource || 'AC') !== cf.power) return false;
    if (cf.preset !== 'all' && e.preset !== cf.preset) return false;
    if (Array.isArray(cf.tags) && cf.tags.length > 0) {
      if (!Array.isArray(e.tags) || !cf.tags.every((tg) => (tg === 'repaste_cpu' ? (e.tags.includes('repaste_cpu') || e.tags.includes('repaste_gpu')) : e.tags.includes(tg)))) return false;
    }
    if (cf.ver !== 'all' && String(e.benchVersion) !== cf.ver) return false;
    if (q) {
      const hay = [
        e.laptopModel,
        lookupMarketingModelName(e),
        e.systemFamily,
        extractLaptopDiagonalClass(e),
        e.cpu,
        e.gpu,
        e.submitter ? `@${e.submitter}` : '',
        e.ramType,
        e.ssdModel,
        e.biosMode,
        e.osVersion,
        ...(Array.isArray(e.tags) ? e.tags : []),
      ]
        .filter(Boolean)
        .join(' ')
        .toLowerCase();
      if (!hay.includes(q)) return false;
    }
    return true;
  });
}

// Group medians safely:
// - Normal mode: Model + CPU + GPU + GPU Type + BIOS Power Mode
// - CPU-only filter mode: Model + CPU + BIOS Power Mode (no artificial GPU split)
// - Telemetry isolation: CPU stats strictly from runs with CPU scores; GPU stats strictly from runs with GPU scores.
// - Never fabricate Combo from separate users: Combo median comes strictly from real Combo runs.
function buildModelMedians(entries) {
  const cpuOnlyGrouping = state.colFilters.runType === 'cpu';
  const groups = new Map();
  for (const e of entries) {
    const diag = extractLaptopDiagonalClass(e);
    const key = cpuOnlyGrouping
      ? [
          (e.laptopModel || '').toLowerCase(),
          diag,
          (e.cpu || '').toLowerCase(),
          (e.biosMode || '').toLowerCase(),
          `v${e.benchVersion || 1}`,
        ].join('|')
      : [
          (e.laptopModel || '').toLowerCase(),
          diag,
          (e.cpu || '').toLowerCase(),
          (e.gpu || '').toLowerCase(),
          e.gpuType || '',
          (e.biosMode || '').toLowerCase(),
          `v${e.benchVersion || 1}`,
        ].join('|');
    if (!groups.has(key)) groups.set(key, []);
    groups.get(key).push(e);
  }
  const rows = [];
  for (const [key, list] of groups.entries()) {
    const sample = list[0];
    const authors = new Set(list.map((x) => x.submitter).filter(Boolean));
    const comboRuns = list.filter((x) => isStrictComboRun(x));
    const cpuRuns = list.filter((x) => x.cpuMultiScore > 0 || x.cpuScore > 0 || x.cpuSingleScore > 0);
    const gpuRuns = cpuOnlyGrouping ? [] : list.filter((x) => x.gpuScore > 0);
    const countMap = (vals) => {
      const m = new Map();
      for (const v of vals) {
        if (!v) continue;
        m.set(v, (m.get(v) || 0) + 1);
      }
      return Array.from(m.entries());
    };
    const commonOrVarious = (sourceList, getter, maxJoinLen = 36) => {
      const buckets = new Map();
      for (const entry of sourceList) {
        const raw = getter(entry);
        if (raw === null || raw === undefined || raw === '') continue;
        const val = String(raw);
        if (!buckets.has(val)) buckets.set(val, []);
        buckets.get(val).push(entry);
      }
      const items = Array.from(buckets.entries())
        .map(([value, entries]) => ({ value, count: entries.length, entries }))
        .sort((a, b) => b.count - a.count || a.value.localeCompare(b.value));
      if (items.length === 0) return null;
      if (items.length === 1) return items[0].value;
      const shortJoin = items.length <= 2 ? items.map((i) => i.value).join(' / ') : '';
      return {
        _various: items.length,
        _shortLabel: shortJoin && shortJoin.length <= maxJoinLen ? shortJoin : null,
        _items: items,
      };
    };
    const buildRamFull = (x) => [
      x.ramGb ? `${x.ramGb} GB` : null,
      x.ramType,
      x.ramMhz ? `${x.ramMhz} MHz` : null,
      x.ramChannels,
    ].filter(Boolean).join(' · ');
    const buildRamShort = (x) => (x.ramGb ? `${x.ramGb} GB${x.ramType ? ` ${x.ramType}` : ''}` : null);
    const allStock = list.every((x) => isPureStock(x));
    const allTuned = list.every((x) => !isPureStock(x));

    const splitCoolRuns = cpuOnlyGrouping
      ? []
      : list.filter((x) => resolveEffectiveCoolingScope(x) === 'split' && x.coolingScore !== null && x.coolingScore !== undefined);
    const combinedCoolVals = cpuOnlyGrouping
      ? []
      : list.map((x) => getCombinedCoolingValue(x)).filter((v) => v !== null && v !== undefined);
    const groupSplitCooling = median(splitCoolRuns.map((x) => x.coolingScore));
    const groupCombinedCooling = median(combinedCoolVals);
    const groupCoolingScope = groupSplitCooling !== null ? 'split' : (groupCombinedCooling !== null ? 'combined' : null);

    rows.push({
      ...sample,
      _isGroup: true,
      _groupKey: key,
      _cpuOnlyGroup: cpuOnlyGrouping,
      _runCount: list.length,
      _authorCount: authors.size,
      _comboCount: comboRuns.length,
      _cpuCount: cpuRuns.length,
      _gpuCount: gpuRuns.length,
      _allStock: allStock,
      _allTuned: allTuned,
      _presetCounts: countMap(list.map((x) => x.preset)),
      _powerCounts: countMap(list.map((x) => x.powerSource || 'AC')),
      _displayOutCounts: countMap(list.map((x) => x.displayOutput)),
      _driverCommon: commonOrVarious(gpuRuns, (x) => x.gpuDriver, 28),
      _tgpCommon: commonOrVarious(gpuRuns, (x) => (x.vbiosTgpW ? `${x.vbiosTgpW} W` : null), 20),
      _ramFullCommon: commonOrVarious(list, buildRamFull, 44),
      _ramShortCommon: commonOrVarious(list, buildRamShort, 24),
      _displayCommon: commonOrVarious(list, (x) => x.displaySpec, 36),
      _osCommon: commonOrVarious(list, (x) => x.osVersion, 36),
      _cpuTopoCommon: commonOrVarious(list, (x) => x.cpuTopology, 24),
      _ramFormCommon: commonOrVarious(list, (x) => x.ramFormFactor, 32),
      _storageCommon: commonOrVarious(list, (x) => x.storageSummary || x.ssdModel, 40),
      _panelCommon: commonOrVarious(list, (x) => x.panelInfo, 42),
      _hzCommon: commonOrVarious(list, (x) => x.supportedRefreshRates, 32),
      _biosVerCommon: commonOrVarious(list, (x) => x.biosVersion, 20),
      _batWhCommon: commonOrVarious(list, (x) => (x.batteryDesignWh ? `${x.batteryDesignWh} Wh` : null), 20),
      _wifiCommon: commonOrVarious(list, (x) => x.wifiAdapter, 42),
      _vbsCommon: commonOrVarious(list, (x) => x.vbsHvci, 16),
      _onboardDgpuCommon: commonOrVarious(list, (x) => (x.gpuType !== 'dGPU' && x.onboardDgpu ? x.onboardDgpu : null), 42),
      _igpuModeCommon: commonOrVarious(list, (x) => x.igpuPowerMode || null, 28),
      verified: list.some((x) => x.verified),
      comboScore: cpuOnlyGrouping ? null : median(comboRuns.map((x) => x.comboScore)),
      cpuSingleScore: median(cpuRuns.map((x) => x.cpuSingleScore)),
      cpuMultiScore: median(cpuRuns.map((x) => x.cpuMultiScore)),
      cpuScore: median(cpuRuns.map((x) => x.cpuScore)),
      gpuScore: median(gpuRuns.map((x) => x.gpuScore)),
      coolingScope: groupCoolingScope,
      coolingScore: groupSplitCooling,
      combinedCoolingScore: groupCombinedCooling,
      coolingFlags: [],
      coolDownDropC: splitCoolRuns.length > 0
        ? median(splitCoolRuns.map((x) => x.coolDownDropC))
        : median(list.filter((x) => resolveEffectiveCoolingScope(x) === 'combined').map((x) => x.comboCoolDownC ?? x.coolDownDropC)),
      coolDownCpuC: median(splitCoolRuns.map((x) => x.coolDownCpuC)),
      coolDownGpuC: median(splitCoolRuns.map((x) => x.coolDownGpuC)),
      fan1MaxRpm: median(list.map((x) => x.fan1MaxRpm)),
      fan2MaxRpm: median(list.map((x) => x.fan2MaxRpm)),
      fanPwmMaxPct: median(list.map((x) => x.fanPwmMaxPct)),
      cpuBaseGhz: median(cpuRuns.map((x) => x.cpuBaseGhz), 2),
      cpuWarmupDropPct: median(cpuRuns.map((x) => x.cpuWarmupDropPct), 1),
      gpuWarmupDropPct: median(gpuRuns.map((x) => x.gpuWarmupDropPct), 1),
      comboCpuMedianC: median(list.map((x) => x.comboCpuMedianC)),
      comboGpuMedianC: median(list.map((x) => x.comboGpuMedianC)),
      comboCpuAvgW: cpuOnlyGrouping ? null : median(list.map((x) => x.comboCpuAvgW), 1),
      comboGpuAvgW: cpuOnlyGrouping ? null : median(list.map((x) => x.comboGpuAvgW), 1),
      comboTotalW: cpuOnlyGrouping ? null : median(list.map((x) => computeSustainedCombinedWatts(x)), 1),
      comboStabilityPct: median(list.map((x) => x.comboStabilityPct), 1),
      comboCoolDownC: median(list.map((x) => x.comboCoolDownC)),
      cpuStabilityPct: median(cpuRuns.map((x) => x.cpuStabilityPct), 1),
      gpuStabilityPct: median(gpuRuns.map((x) => x.gpuStabilityPct), 1),
      cpuMedianC: median(cpuRuns.map((x) => x.cpuMedianC)),
      cpuPeakC: median(cpuRuns.map((x) => x.cpuPeakC)),
      initialCpuC: median(cpuRuns.map((x) => x.initialCpuC)),
      cpuAvgW: median(cpuRuns.map((x) => x.cpuAvgW), 1),
      cpuMaxW: median(cpuRuns.map((x) => x.cpuMaxW), 1),
      cpuMedianGhz: median(cpuRuns.map((x) => x.cpuMedianGhz), 2),
      cpuMaxGhz: median(cpuRuns.map((x) => x.cpuMaxGhz), 2),
      gpuMedianC: median(gpuRuns.map((x) => x.gpuMedianC)),
      gpuPeakC: median(gpuRuns.map((x) => x.gpuPeakC)),
      initialGpuC: median(gpuRuns.map((x) => x.initialGpuC)),
      gpuAvgW: median(gpuRuns.map((x) => x.gpuAvgW), 1),
      gpuMaxW: median(gpuRuns.map((x) => x.gpuMaxW), 1),
      gpuPkgW: median(gpuRuns.map((x) => x.gpuPkgW), 1),
      gpuMedianMhz: median(gpuRuns.map((x) => x.gpuMedianMhz)),
      gpuMaxMhz: median(gpuRuns.map((x) => x.gpuMaxMhz)),
      displayOutput: null,
      ocEnabled: allTuned,
      tags: [],
      issueNumber: null,
      issueUrl: null,
      submitter: null,
    });
  }
  return rows;
}

function getSortNumericValue(row, key) {
  if (key === 'cpuEff') return computeCpuEff(row);
  if (key === 'gpuEff') return computeGpuEff(row);
  if (key === 'comboTotalW') return computeSustainedCombinedWatts(row);
  if (key === 'gpuAvgW') {
    const { watts } = getEffectiveGpuWattsForEff(row);
    return watts ?? row.gpuAvgW ?? null;
  }
  return row[key];
}

function getCoolingSortTierAndVal(row, sortKey) {
  const scope = resolveEffectiveCoolingScope(row);
  const splitVal = getSplitCoolingValue(row);
  const combVal = getCombinedCoolingValue(row);
  const singleVal = (scope === 'cpu' || scope === 'gpu') && row.coolingScore !== null && row.coolingScore !== undefined
    ? row.coolingScore
    : null;
  const totalW = computeSustainedCombinedWatts(row);

  if (sortKey === 'comboTotalW') {
    if (totalW !== null) return { tier: 0, val: totalW, tie: splitVal ?? combVal ?? -1 };
    if (splitVal !== null) return { tier: 1, val: null, tie: splitVal };
    if (combVal !== null) return { tier: 2, val: null, tie: combVal };
    return { tier: 3, val: null, tie: -1 };
  }
  // Default coolingScore sort: split (CPU -> GPU) > combined-only (CPU + GPU) > gray single-chip > none.
  if (splitVal !== null) return { tier: 0, val: splitVal, tie: totalW ?? row.coolDownDropC ?? -1 };
  if (combVal !== null) return { tier: 1, val: combVal, tie: totalW ?? row.coolDownDropC ?? -1 };
  if (singleVal !== null) return { tier: 2, val: singleVal, tie: row.coolDownDropC ?? -1 };
  return { tier: 3, val: null, tie: -1 };
}

function sortRows(rows) {
  const dir = state.sortDir === 'asc' ? 1 : -1;
  const key = state.sortKey;
  return [...rows].sort((a, b) => {
    if (key === 'laptopModel') {
      const brandCmp = extractBrand(a).localeCompare(extractBrand(b));
      if (brandCmp !== 0) return brandCmp * dir;
      return (a.laptopModel || '').localeCompare(b.laptopModel || '') * dir;
    }
    if (key === 'coolingScore' || key === 'comboTotalW') {
      const ca = getCoolingSortTierAndVal(a, key);
      const cb = getCoolingSortTierAndVal(b, key);
      // Tier order NEVER inverts on ascending sort so single-chip gray runs and nulls stay below full runs.
      if (ca.tier !== cb.tier) return ca.tier - cb.tier;
      if (ca.val === null && cb.val === null) return cb.tie - ca.tie;
      if (ca.val === null) return 1;
      if (cb.val === null) return -1;
      if (ca.val !== cb.val) return (ca.val - cb.val) * dir;
      return (cb.tie - ca.tie);
    }
    const av = getSortNumericValue(a, key);
    const bv = getSortNumericValue(b, key);
    const aNull = av === null || av === undefined || Number.isNaN(av);
    const bNull = bv === null || bv === undefined || Number.isNaN(bv);
    if (aNull && bNull) return 0;
    if (aNull) return 1;
    if (bNull) return -1;
    return (av - bv) * dir;
  });
}

function shortenChipName(raw) {
  if (!raw || typeof raw !== 'string') return '—';
  let s = raw
    .replace(/\(R\)|\(TM\)|®|™/gi, '')
    .replace(/\bwith\s+Radeon.*$/i, '')
    .replace(/\bw\/\s*Radeon.*$/i, '')
    .replace(/^Intel\s+Core\s+/i, 'Core ')
    .replace(/^AMD\s+/i, '')
    .replace(/^NVIDIA\s+GeForce\s+/i, '')
    .replace(/\bLaptop\s+GPU\b/i, 'Laptop')
    .replace(/\bGraphics\b/i, '')
    .replace(/\s+/g, ' ')
    .trim();
  return s || raw.trim();
}

function fmtShortDate(iso) {
  if (!iso) return '—';
  const d = new Date(iso);
  if (Number.isNaN(d.getTime())) return iso;
  const locale = state.lang === 'ru' ? 'ru-RU' : state.lang === 'zh' ? 'zh-CN' : 'en-US';
  return d.toLocaleDateString(locale, { day: 'numeric', month: 'short' });
}

function renderKpis() {
  const tr = t();
  const entries = state.entries;
  document.getElementById('kpiRuns').textContent = fmtNum(entries.length);
  const verifiedCount = entries.filter((e) => e.verified).length;
  const manualCount = Math.max(0, entries.length - verifiedCount);
  const verEl = document.getElementById('kpiVerifiedBadge');
  if (verEl) {
    if (entries.length > 0) {
      verEl.textContent = tr.kpiVerifiedMini(verifiedCount, manualCount);
      verEl.classList.remove('hidden');
    } else {
      verEl.textContent = '—';
      verEl.classList.add('hidden');
    }
  }
  const updEl = document.getElementById('kpiUpdated');
  if (updEl) {
    updEl.textContent = state.updatedAt ? fmtShortDate(state.updatedAt) : '—';
    updEl.title = state.updatedAt ? tr.updatedAt(fmtDate(state.updatedAt)) : '';
  }

  const models = new Set(entries.map((e) => getModelFilterKey(e).toLowerCase()).filter(Boolean));
  const gpus = new Set(entries.map((e) => (e.gpu || '').toLowerCase()).filter(Boolean));
  const cpus = new Set(entries.map((e) => (e.cpu || '').toLowerCase()).filter(Boolean));
  document.getElementById('kpiModels').textContent = fmtNum(models.size);
  document.getElementById('kpiGpus').textContent = gpus.size ? `${gpus.size} GPU` : '—';
  const cpuCntEl = document.getElementById('kpiCpus');
  if (cpuCntEl) {
    cpuCntEl.textContent = cpus.size ? `${cpus.size} CPU` : '—';
    cpuCntEl.classList.toggle('hidden', !cpus.size);
  }

  const topCombo = entries.reduce((best, e) => (isStrictComboRun(e) && (e.comboScore || 0) > (best?.comboScore || 0) ? e : best), null);
  const topGpu = entries.reduce((best, e) => ((e.gpuScore || 0) > (best?.gpuScore || 0) ? e : best), null);
  const topCpu = entries.reduce((best, e) => ((e.cpuMultiScore || 0) > (best?.cpuMultiScore || 0) ? e : best), null);
  const effCpu = entries.reduce((best, e) => {
    const ev = computeCpuEff(e);
    const bv = computeCpuEff(best);
    return ev !== null && (bv === null || ev > bv) ? e : best;
  }, null);
  const effGpu = entries.reduce((best, e) => {
    const ev = computeGpuEff(e);
    const bv = computeGpuEff(best);
    return ev !== null && (bv === null || ev > bv) ? e : best;
  }, null);

  const leader = topCombo || topGpu || topCpu;
  state.leaderEntry = leader || null;
  state.quadLeaders = { cpu: topCpu, gpu: topGpu, effCpu, effGpu };

  const leaderCard = document.getElementById('kpiLeaderCard');
  const leaderLabel = leaderCard?.querySelector('.kpi-label');
  if (leaderLabel) {
    leaderLabel.textContent = topCombo ? tr.kpiLeaders : (topGpu ? tr.kpiLeadersFallbackGpu : (topCpu ? tr.kpiLeadersFallbackCpu : tr.kpiLeaders));
  }
  if (leaderCard) {
    leaderCard.title = leader ? tr.kpiLeaderTip : '';
    leaderCard.classList.toggle('kpi-card-clickable', Boolean(leader));
  }
  const leaderScore = topCombo ? topCombo.comboScore : (topGpu ? topGpu.gpuScore : (topCpu ? topCpu.cpuMultiScore : null));
  document.getElementById('kpiLeaders').textContent = leaderScore ? fmtNum(leaderScore) : '—';
  const leaderName = leader ? formatDisplayModelName(leader) : '—';
  document.getElementById('kpiLeaderModel').textContent = leaderName;

  const setMini = (btnId, valId, chipId, entry, valText, chipFull, accentCls, unitText = '') => {
    const btn = document.getElementById(btnId);
    const valEl = document.getElementById(valId);
    const chipEl = document.getElementById(chipId);
    if (!btn || !valEl || !chipEl) return;
    btn.disabled = !entry;
    valEl.textContent = valText || '—';
    if (unitText && valText && valText !== '—') {
      const unitSpan = document.createElement('span');
      unitSpan.className = 'kpi-mini-unit';
      unitSpan.textContent = unitText;
      valEl.appendChild(unitSpan);
    }
    valEl.className = `kpi-mini-val ${accentCls || ''}`.trim();
    chipEl.textContent = entry ? shortenChipName(chipFull) : '—';
    btn.title = entry ? `${chipFull} · ${entry.laptopModel}` : '';
  };

  const fmtEffNum = (val) => (val === null || val === undefined || !(val > 0)) ? '—' : (val >= 10 ? fmtNum(Math.round(val)) : fmtDec(val, 1));
  setMini('kpiTopCpuBtn', 'kpiTopCpuVal', 'kpiTopCpuChip', topCpu, topCpu?.cpuMultiScore ? fmtNum(topCpu.cpuMultiScore) : '—', topCpu?.cpu, topCpu ? getCpuBrandClass(topCpu.cpu) : '');
  setMini('kpiTopGpuBtn', 'kpiTopGpuVal', 'kpiTopGpuChip', topGpu, topGpu?.gpuScore ? fmtNum(topGpu.gpuScore) : '—', topGpu?.gpu, topGpu ? getGpuBrandClass(topGpu.gpu, topGpu.gpuType) : '');
  setMini('kpiEffCpuBtn', 'kpiEffCpuVal', 'kpiEffCpuChip', effCpu, fmtEffNum(computeCpuEff(effCpu)), effCpu?.cpu, 'kpi-mini-eff', tr.effUnit);
  setMini('kpiEffGpuBtn', 'kpiEffGpuVal', 'kpiEffGpuChip', effGpu, fmtEffNum(computeGpuEff(effGpu)), effGpu?.gpu, 'kpi-mini-eff', tr.effUnit);
}

function getSubSortShortBadge(sortKey) {
  const tr = t();
  switch (sortKey) {
    case 'cpuMedianGhz': return tr.sortShortClockCpu;
    case 'gpuMedianMhz': return tr.sortShortClockGpu;
    case 'cpuMedianC':
    case 'gpuMedianC': return tr.sortShortTemp;
    case 'cpuAvgW':
    case 'gpuAvgW': return tr.sortShortPower;
    case 'cpuEff':
    case 'gpuEff': return tr.sortShortEff;
    case 'comboTotalW': return tr.sortShortCoolWatts;
    default: return '';
  }
}

function renderSortArrows() {
  const arrowSym = state.sortDir === 'asc' ? '▲' : '▼';
  document.querySelectorAll('.lb-table thead th.sortable').forEach((th) => {
    const arrow = th.querySelector('.sort-arrow');
    if (!arrow) return;
    const baseKey = th.getAttribute('data-sort');
    if (baseKey === state.sortKey) {
      arrow.textContent = arrowSym;
    } else if (baseKey === 'cpuMultiScore' && CPU_SORT_KEYS.has(state.sortKey)) {
      arrow.textContent = `· ${getSubSortShortBadge(state.sortKey)} ${arrowSym}`;
    } else if (baseKey === 'gpuScore' && GPU_SORT_KEYS.has(state.sortKey)) {
      arrow.textContent = `· ${getSubSortShortBadge(state.sortKey)} ${arrowSym}`;
    } else if (baseKey === 'coolingScore' && COOLING_SORT_KEYS.has(state.sortKey)) {
      arrow.textContent = `· ${getSubSortShortBadge(state.sortKey)} ${arrowSym}`;
    } else {
      arrow.textContent = '';
    }
  });
}

function renderHeaderFilterState(compareBaseRow = null) {
  const tr = t();
  const cf = state.colFilters;
  const activeMap = {
    runType: cf.runType !== 'all',
    hw: cf.cpu !== 'all' || cf.gpuModel !== 'all',
    cpu: cf.cpuCap !== 'all' || (CPU_SORT_KEYS.has(state.sortKey) && state.sortKey !== 'cpuMultiScore'),
    gpu: cf.gpuTune !== 'all' || (GPU_SORT_KEYS.has(state.sortKey) && state.sortKey !== 'gpuScore'),
    cooling: state.sortKey === 'comboTotalW',
    cond: cf.bios !== 'all' || cf.power !== 'all' || cf.preset !== 'all' || (Array.isArray(cf.tags) && cf.tags.length > 0) || cf.ver !== 'all',
  };
  document.querySelectorAll('.th-filter-btn').forEach((btn) => {
    btn.classList.toggle('active', Boolean(activeMap[btn.getAttribute('data-popover')]));
  });

  const pillsHost = document.getElementById('activeFilterPills');
  if (!pillsHost) return;
  pillsHost.replaceChildren();

  const pills = [];
  if (cf.runType !== 'all') {
    const rtLabel = cf.runType === 'combo' ? tr.typeCombo : cf.runType === 'cpu' ? tr.typeCpu : cf.runType === 'dgpu' ? tr.typeDgpu : tr.typeIgpu;
    pills.push([rtLabel, 'runType']);
  }
  if (cf.cpu !== 'all') pills.push([`CPU: ${cf.cpu}`, 'cpu']);
  if (cf.gpuModel !== 'all') pills.push([`GPU: ${cf.gpuModel}`, 'gpuModel']);
  if (cf.cpuCap !== 'all') pills.push([cf.cpuCap === 'uncapped' ? tr.optCpuUncapped : tr.optCpuCapped, 'cpuCap']);
  if (cf.gpuTune !== 'all') {
    const lbl = cf.gpuTune === 'stock' ? tr.optStock : cf.gpuTune === 'oc' ? tr.optOc : tr.optLimited;
    pills.push([`GPU: ${lbl}`, 'gpuTune']);
  }
  if (cf.bios !== 'all') pills.push([`${tr.popBiosLabel}: ${cf.bios}`, 'bios']);
  if (cf.power !== 'all') pills.push([cf.power === 'AC' ? tr.powerAc : tr.powerBattery, 'power']);
  if (cf.preset !== 'all') pills.push([`${tr.popPresetLabel}: ${cf.preset}`, 'preset', null]);
  if (Array.isArray(cf.tags)) {
    for (const tg of cf.tags) {
      pills.push([tr.tags[tg] || tg, 'tags', tg]);
    }
  }
  if (cf.ver !== 'all') pills.push([`v${cf.ver}`, 'ver', null]);

  if (compareBaseRow) {
    const cmpLabel = formatDisplayModelName(compareBaseRow);
    const cmpBtn = el('button', 'pill-btn', `☑ ${tr.comparingVs(cmpLabel)} ×`);
    cmpBtn.type = 'button';
    cmpBtn.addEventListener('click', () => {
      state.compareKey = null;
      renderTable();
    });
    pillsHost.appendChild(cmpBtn);
  }

  if (state.customSlice) {
    const sliceBtn = el('button', 'pill-btn', `${state.customSlice.label} ×`);
    sliceBtn.type = 'button';
    sliceBtn.addEventListener('click', () => {
      state.customSlice = null;
      renderTable();
    });
    pillsHost.appendChild(sliceBtn);
  }

  if (pills.length === 0) {
    if (!compareBaseRow && !state.customSlice) {
      const hintTxt = state.view === 'models'
        ? (cf.runType === 'cpu' ? tr.hintMediansCpu : tr.hintMedians)
        : tr.hintRuns;
      pillsHost.appendChild(el('span', '', hintTxt));
    }
    return;
  }

  pillsHost.appendChild(el('span', '', tr.activeColFilters));
  for (const [text, key, subVal] of pills) {
    const btn = el('button', 'pill-btn', `${text} ×`);
    btn.type = 'button';
    btn.addEventListener('click', () => {
      if (key === 'tags' && subVal) {
        state.colFilters.tags = state.colFilters.tags.filter((x) => x !== subVal);
      } else {
        state.colFilters[key] = 'all';
        if (key === 'ver') {
          const selVer = document.getElementById('selBenchVer');
          if (selVer) selVer.value = 'all';
        }
      }
      renderTable();
    });
    pillsHost.appendChild(btn);
  }
}

function buildSelect(options, currentVal, onChange) {
  const sel = document.createElement('select');
  for (const [val, label] of options) {
    const opt = el('option', '', label);
    opt.value = val;
    sel.appendChild(opt);
  }
  sel.value = options.some(([v]) => v === currentVal) ? currentVal : 'all';
  sel.addEventListener('change', () => onChange(sel.value));
  return sel;
}

function openColPopover(type, anchorBtn) {
  const pop = document.getElementById('colPopover');
  if (!pop) return;
  if (state.openPopover === type && !pop.classList.contains('hidden')) {
    pop.classList.add('hidden');
    state.openPopover = null;
    return;
  }

  state.openPopover = type;
  const tr = t();
  const cf = state.colFilters;
  const uniqSorted = (vals) => Array.from(new Set(vals.filter(Boolean))).sort((a, b) => a.localeCompare(b));
  pop.replaceChildren();

  const addField = (labelText, selectNode) => {
    const wrap = document.createElement('label');
    wrap.appendChild(el('span', '', labelText));
    wrap.appendChild(selectNode);
    pop.appendChild(wrap);
  };

  const appendSortChips = (sortSpecs) => {
    pop.appendChild(el('div', 'col-popover-title', tr.popSortByTitle));
    const grid = el('div', 'sort-chip-grid');
    for (const [key, label, defaultDir] of sortSpecs) {
      const isAct = state.sortKey === key;
      const dirMark = isAct ? (state.sortDir === 'asc' ? ' ▲' : ' ▼') : '';
      const btn = el('button', `sort-chip-btn${isAct ? ' active' : ''}`, `${label}${dirMark}`);
      btn.type = 'button';
      btn.addEventListener('click', () => {
        if (state.sortKey === key) {
          state.sortDir = state.sortDir === 'desc' ? 'asc' : 'desc';
        } else {
          state.sortKey = key;
          state.sortDir = defaultDir;
        }
        renderTable();
        closeColPopover();
      });
      grid.appendChild(btn);
    }
    pop.appendChild(grid);
  };

  if (type === 'runType') {
    pop.appendChild(el('div', 'col-popover-title', tr.popRunTypeTitle));
    const opts = [
      ['all', tr.optAllTypes],
      ['combo', tr.typeCombo],
      ['cpu', tr.typeCpu],
      ['dgpu', tr.typeDgpu],
      ['igpu', tr.typeIgpu],
    ];
    pop.appendChild(buildSelect(opts, cf.runType, (v) => { cf.runType = v; renderTable(); }));
  } else if (type === 'hw') {
    pop.appendChild(el('div', 'col-popover-title', tr.popHwTitle));
    const cpus = [['all', tr.optAllCpus], ...uniqSorted(state.entries.map((e) => e.cpu)).map((x) => [x, x])];
    const gpus = [['all', tr.optAllGpus], ...uniqSorted(state.entries.map((e) => e.gpu)).map((x) => [x, x])];
    addField(tr.popCpuLabel, buildSelect(cpus, cf.cpu, (v) => { cf.cpu = v; renderTable(); }));
    addField(tr.popGpuModelLabel, buildSelect(gpus, cf.gpuModel, (v) => { cf.gpuModel = v; renderTable(); }));
  } else if (type === 'cpu') {
    appendSortChips([
      ['cpuMultiScore', tr.sortOptScore, 'desc'],
      ['cpuMedianGhz', tr.sortOptClock, 'desc'],
      ['cpuMedianC', tr.sortOptTemp, 'asc'],
      ['cpuAvgW', tr.sortOptPower, 'asc'],
      ['cpuEff', tr.sortOptEff, 'desc'],
    ]);
    pop.appendChild(el('div', 'col-popover-title', tr.popCpuCapTitle));
    const opts = [['all', tr.optAll], ['uncapped', tr.optCpuUncapped], ['capped', tr.optCpuCapped]];
    pop.appendChild(buildSelect(opts, cf.cpuCap, (v) => {
      cf.cpuCap = v;
      if (v === 'capped') {
        state.stockOnlyByView[state.view] = false;
        const chk = document.getElementById('chkStockOnly');
        if (chk) chk.checked = false;
      }
      renderTable();
    }));
  } else if (type === 'gpu') {
    appendSortChips([
      ['gpuScore', tr.sortOptScore, 'desc'],
      ['gpuMedianMhz', tr.sortOptClock, 'desc'],
      ['gpuMedianC', tr.sortOptTemp, 'asc'],
      ['gpuAvgW', tr.sortOptPower, 'asc'],
      ['gpuEff', tr.sortOptEff, 'desc'],
    ]);
    pop.appendChild(el('div', 'col-popover-title', tr.popGpuTuneTitle));
    const opts = [['all', tr.optAll], ['stock', tr.optStock], ['oc', tr.optOc], ['limited', tr.optLimited]];
    pop.appendChild(buildSelect(opts, cf.gpuTune, (v) => {
      cf.gpuTune = v;
      if (v === 'oc' || v === 'limited') {
        state.stockOnlyByView[state.view] = false;
        const chk = document.getElementById('chkStockOnly');
        if (chk) chk.checked = false;
      }
      renderTable();
    }));
  } else if (type === 'cooling') {
    appendSortChips([
      ['coolingScore', tr.sortOptCoolScore, 'desc'],
      ['comboTotalW', tr.sortOptCoolWatts, 'desc'],
    ]);
  } else if (type === 'cond') {
    pop.appendChild(el('div', 'col-popover-title', tr.popCondTitle));
    const biosOpts = [['all', tr.optAllBios], ...uniqSorted(state.entries.map((e) => e.biosMode)).map((x) => [x, x])];
    addField(tr.popBiosLabel, buildSelect(biosOpts, cf.bios, (v) => { cf.bios = v; renderTable(); }));
    addField(tr.popPowerLabel, buildSelect([['all', tr.optAll], ['AC', tr.optAc], ['Battery', tr.optBattery]], cf.power, (v) => { cf.power = v; renderTable(); }));
    addField(tr.popPresetLabel, buildSelect([['all', tr.optAll], ['Standard', 'Standard'], ['Deep', 'Deep']], cf.preset, (v) => { cf.preset = v; renderTable(); }));

    // Multi-select checkboxes for tags
    const tagWrap = document.createElement('div');
    tagWrap.style.display = 'flex';
    tagWrap.style.flexDirection = 'column';
    tagWrap.style.gap = '4px';
    tagWrap.appendChild(el('span', '', tr.popTagLabel));
    const tagList = el('div', 'tag-check-list');
    for (const [k, label] of Object.entries(tr.tags)) {
      if (k === 'repaste_gpu') continue;
      const itemLbl = el('label', 'tag-check-item');
      const cb = document.createElement('input');
      cb.type = 'checkbox';
      cb.checked = Array.isArray(cf.tags) && cf.tags.includes(k);
      cb.addEventListener('change', () => {
        if (!Array.isArray(cf.tags)) cf.tags = [];
        if (cb.checked) {
          if (!cf.tags.includes(k)) cf.tags.push(k);
        } else {
          cf.tags = cf.tags.filter((x) => x !== k);
        }
        renderTable();
      });
      itemLbl.appendChild(cb);
      itemLbl.appendChild(document.createTextNode(label));
      tagList.appendChild(itemLbl);
    }
    tagWrap.appendChild(tagList);
    pop.appendChild(tagWrap);

    const uniqueVers = uniqSorted(state.entries.map((e) => e.benchVersion ? String(e.benchVersion) : ''));
    if (uniqueVers.length >= 2) {
      const vers = [['all', tr.optAllVer], ...uniqueVers.map((v) => [v, `v${v}`])];
      addField(tr.popVerLabel, buildSelect(vers, cf.ver, (v) => {
        cf.ver = v;
        const selVer = document.getElementById('selBenchVer');
        if (selVer) selVer.value = v;
        renderTable();
      }));
    }
  }

  pop.classList.remove('hidden');
  const rect = anchorBtn.getBoundingClientRect();
  const left = Math.min(window.innerWidth - pop.offsetWidth - 12, Math.max(12, rect.left));
  const top = Math.min(window.innerHeight - pop.offsetHeight - 12, rect.bottom + 6);
  pop.style.left = `${left}px`;
  pop.style.top = `${top}px`;
}

function closeColPopover() {
  const pop = document.getElementById('colPopover');
  if (pop) pop.classList.add('hidden');
  state.openPopover = null;
}

function formatMedMaxPair(med, max, unit, digits = 0) {
  const f = (v) => (v === null || v === undefined ? null : (digits > 0 ? fmtDec(v, digits) : String(Math.round(v))));
  const fm = f(med);
  const fx = f(max);
  if (fm && fx) return `${fm}/${fx} ${unit}`;
  if (fm) return `${fm} ${unit}`;
  if (fx) return `${fx} ${unit}`;
  return null;
}

function appendCompareBadge(td, val, baseVal, isBaseRow) {
  if (!state.compareKey || val === null || val === undefined || val <= 0) return;
  if (isBaseRow) {
    td.appendChild(el('div', 'cmp-delta base', '100%'));
    const wrap = el('div', 'cmp-bar-wrap');
    const fill = el('div', 'cmp-bar-fill base');
    fill.style.width = '100%';
    wrap.appendChild(fill);
    td.appendChild(wrap);
    return;
  }
  if (baseVal === null || baseVal === undefined || baseVal <= 0) return;
  const deltaPct = Math.round(((val - baseVal) / baseVal) * 1000) / 10;
  const cls = deltaPct > 0.05 ? 'pos' : deltaPct < -0.05 ? 'neg' : 'neutral';
  const sign = deltaPct > 0 ? '+' : '';
  td.appendChild(el('div', `cmp-delta ${cls}`, `${sign}${deltaPct.toFixed(1)}%`));
  const wrap = el('div', 'cmp-bar-wrap');
  const fill = el('div', `cmp-bar-fill ${cls}`);
  fill.style.width = `${Math.max(8, Math.min(100, Math.round(Math.abs(deltaPct) * 2)))}%`;
  wrap.appendChild(fill);
  td.appendChild(wrap);
}

function renderTable() {
  const tr = t();
  const filtered = getFilteredEntries();
  const displayRows = sortRows(state.view === 'models' ? buildModelMedians(filtered) : filtered);
  const compareBaseRow = state.compareKey
    ? displayRows.find((r) => getRowCompareKey(r) === state.compareKey) || null
    : null;
  if (state.compareKey && !compareBaseRow) {
    state.compareKey = null;
  }
  renderHeaderFilterState(compareBaseRow);

  const countLbl = document.getElementById('lblResultCount');
  if (countLbl) {
    if (!state.entries.length) {
      countLbl.textContent = '';
    } else if (state.view === 'models') {
      countLbl.textContent = tr.showingModelsCount(displayRows.length, filtered.length, state.entries.length);
    } else {
      countLbl.textContent = tr.showingCount(displayRows.length, state.entries.length);
    }
  }

  const emptyState = document.getElementById('emptyState');
  const tableWrap = document.getElementById('tableWrap');
  const tbody = document.getElementById('lbBody');
  tbody.replaceChildren();

  if (displayRows.length === 0) {
    tableWrap.classList.add('hidden');
    emptyState.classList.remove('hidden');
    const isTrulyEmpty = state.entries.length === 0;
    document.getElementById('emptyTitle').textContent = isTrulyEmpty ? tr.emptyTitle : tr.noMatchesTitle;
    document.getElementById('emptyBody').textContent = isTrulyEmpty ? tr.emptyBody : tr.noMatchesBody;
    document.querySelector('.empty-steps').classList.toggle('hidden', !isTrulyEmpty);
    document.querySelector('.empty-actions').classList.toggle('hidden', !isTrulyEmpty);
    return;
  }

  emptyState.classList.add('hidden');
  tableWrap.classList.remove('hidden');
  renderSortArrows();

  displayRows.forEach((row, idx) => {
    const rowKey = getRowCompareKey(row);
    const isCmpBase = Boolean(state.compareKey && rowKey === state.compareKey);
    const runType = classifyRunType(row);
    const hasGpuScore = row.gpuScore !== null && row.gpuScore !== undefined && row.gpuScore > 0;

    const trEl = document.createElement('tr');
    if (isCmpBase) trEl.classList.add('row-compare-base');
    trEl.tabIndex = 0;
    trEl.addEventListener('click', () => openDetailModal(row));
    trEl.addEventListener('keydown', (ev) => {
      if (ev.key === 'Enter' || ev.key === ' ') {
        ev.preventDefault();
        openDetailModal(row);
      }
    });

    // Compare checkbox (☑)
    const tdCmp = el('td', 'col-cmp');
    const chk = document.createElement('input');
    chk.type = 'checkbox';
    chk.className = 'cmp-chk';
    chk.checked = isCmpBase;
    chk.title = tr.colCompareTip;
    chk.setAttribute('aria-label', tr.colCompareTip);
    chk.addEventListener('click', (ev) => ev.stopPropagation());
    chk.addEventListener('change', (ev) => {
      ev.stopPropagation();
      state.compareKey = chk.checked ? rowKey : null;
      renderTable();
    });
    tdCmp.addEventListener('click', (ev) => ev.stopPropagation());
    tdCmp.appendChild(chk);
    trEl.appendChild(tdCmp);

    // Rank
    trEl.appendChild(el('td', 'col-rank', idx + 1));

    // Laptop, Hardware & Author
    const tdHw = el('td');
    const nameRow = el('div', 'model-name');
    const displayModel = formatDisplayModelName(row);
    const nameSpan = el('span', 'model-name-text');
    appendDisplayModelName(nameSpan, displayModel);
    nameRow.appendChild(nameSpan);
    if (row.verified) {
      nameRow.appendChild(el('span', 'pill pill-green', `✓ ${tr.verifiedBadge}`));
    }
    if (row._isGroup) {
      const grpTxt = row._authorCount > 0 ? tr.runsAndAuthors(row._runCount, row._authorCount) : tr.runsCount(row._runCount);
      nameRow.appendChild(el('span', 'pill pill-cyan', grpTxt));
    }
    tdHw.appendChild(nameRow);

    const fmtGrpVal = (v) => (v && typeof v === 'object' && v._various ? (v._shortLabel || tr.variousCount(v._various)) : (v || ''));
    const dgpuVramType = row.gpuType === 'dGPU' ? inferLaptopDgpuVramType(row.gpu) : null;
    const vramBadge = row.gpuType === 'dGPU'
      ? (row.gpuVramGb ? tr.vramGb(row.gpuVramGb, dgpuVramType) : '')
      : (row.gpuVramGb ? tr.vramSharedBiosShort(row.gpuVramGb) : tr.vramSharedShort);
    const ramText = row._isGroup
      ? fmtGrpVal(row._ramShortCommon)
      : (row.ramGb ? `${row.ramGb} GB${row.ramType ? ` ${row.ramType}` : ''}` : '');
    const tgpText = row._isGroup ? fmtGrpVal(row._tgpCommon) : (row.vbiosTgpW ? `${row.vbiosTgpW} W` : '');
    const gpuText = row._cpuOnlyGroup
      ? ''
      : [row.gpu, vramBadge, tgpText].filter(Boolean).join(' · ');
    tdHw.appendChild(el('div', 'hw-line', [gpuText ? formatDisplayCpuName(row.cpu) : row.cpu, gpuText, ramText].filter(Boolean).join(' • ')));

    if (!row._isGroup && (row.submitter || row.submittedAt)) {
      const meta = el('div', 'meta-line');
      if (row.submitter) meta.appendChild(el('span', 'author-tag', `@${row.submitter}`));
      if (row.submittedAt) meta.appendChild(el('span', '', fmtDate(row.submittedAt)));
      tdHw.appendChild(meta);
    }
    trEl.appendChild(tdHw);

    // Combo
    const tdCombo = el('td', 'num col-combo-cell');
    tdCombo.appendChild(el('div', 'score-main score-combo accent-cyan', fmtNum(row.comboScore)));
    appendCompareBadge(tdCombo, row.comboScore, compareBaseRow?.comboScore, isCmpBase);
    const rtBadge = runType === 'combo' ? tr.badgeCombo : runType === 'cpu' ? tr.badgeCpu : runType === 'dgpu' ? tr.badgeDgpu : tr.badgeIgpu;
    const comboSub = row._isGroup ? rtBadge : [rtBadge, row.preset].filter(Boolean).join(' · ');
    tdCombo.appendChild(el('div', 'score-sub', comboSub));
    trEl.appendChild(tdCombo);

    // CPU SC (brand colored: Intel blue / AMD orange)
    const cpuBrandCls = getCpuBrandClass(row.cpu);
    const tdSc = el('td', 'num');
    tdSc.appendChild(el('div', `score-main ${row.cpuSingleScore > 0 ? cpuBrandCls : ''}`.trim(), fmtNum(row.cpuSingleScore)));
    appendCompareBadge(tdSc, row.cpuSingleScore, compareBaseRow?.cpuSingleScore, isCmpBase);
    trEl.appendChild(tdSc);

    // CPU MC + compact telemetry (Line 1: GHz · W, Line 2: °C · % · pts/W)
    const tdMc = el('td', 'num');
    tdMc.appendChild(el('div', `score-main ${row.cpuMultiScore > 0 ? cpuBrandCls : ''}`.trim(), fmtNum(row.cpuMultiScore)));
    appendCompareBadge(tdMc, row.cpuMultiScore, compareBaseRow?.cpuMultiScore, isCmpBase);
    const cpuFreq = formatMedMaxPair(row.cpuMedianGhz, row.cpuMaxGhz, 'GHz', 2);
    const cpuW = formatMedMaxPair(row.cpuAvgW, row.cpuMaxW, 'W', 1);
    const cpuT = formatMedMaxPair(row.cpuMedianC, row.cpuPeakC, '°C', 0);
    const cpuStab = row.cpuStabilityPct !== null && row.cpuStabilityPct !== undefined ? `${fmtDec(row.cpuStabilityPct, 0)}%` : null;
    const cpuEffVal = computeCpuEff(row);
    const cpuEffStr = fmtEffValue(cpuEffVal);
    const cpuLine1 = [cpuFreq, cpuW].filter(Boolean).join(' · ');
    if (cpuLine1) tdMc.appendChild(el('div', 'score-sub', cpuLine1));
    if (cpuT || cpuStab || cpuEffStr) {
      const sub2 = el('div', 'score-sub');
      const base2 = [cpuT, cpuStab].filter(Boolean).join(' · ');
      if (base2) sub2.appendChild(document.createTextNode(base2));
      if (cpuEffStr) {
        if (base2) sub2.appendChild(document.createTextNode(' · '));
        const effSpan = el('span', `eff-badge${state.sortKey === 'cpuEff' ? ' active' : ''}`, `⚡ ${cpuEffStr}`);
        effSpan.title = tr.effTipCpu;
        sub2.appendChild(effSpan);
      }
      tdMc.appendChild(sub2);
    }
    trEl.appendChild(tdMc);

    // GPU + compact telemetry (brand colored: NVIDIA green / Intel blue / AMD orange)
    const tdGpu = el('td', 'num');
    const gpuScoreAccent = row.gpuScore > 0 ? getGpuBrandClass(row.gpu, row.gpuType) : '';
    tdGpu.appendChild(el('div', `score-main ${gpuScoreAccent}`.trim(), fmtNum(row.gpuScore)));
    appendCompareBadge(tdGpu, row.gpuScore, compareBaseRow?.gpuScore, isCmpBase);
    const gpuFreq = formatMedMaxPair(row.gpuMedianMhz, row.gpuMaxMhz, 'MHz', 0);
    const gpuW = formatMedMaxPair(row.gpuAvgW, row.gpuMaxW, 'W', 1);
    const gpuT = formatMedMaxPair(row.gpuMedianC, row.gpuPeakC, '°C', 0);
    const gpuStab = row.gpuStabilityPct !== null && row.gpuStabilityPct !== undefined ? `${fmtDec(row.gpuStabilityPct, 0)}%` : null;
    const gpuEffVal = computeGpuEff(row);
    const gpuEffStr = fmtEffValue(gpuEffVal);
    const gpuLine1 = [gpuFreq, gpuW].filter(Boolean).join(' · ');
    if (gpuLine1) tdGpu.appendChild(el('div', 'score-sub', gpuLine1));
    if (gpuT || gpuStab || gpuEffStr) {
      const sub2 = el('div', 'score-sub');
      const base2 = [gpuT, gpuStab].filter(Boolean).join(' · ');
      if (base2) sub2.appendChild(document.createTextNode(base2));
      if (gpuEffStr) {
        if (base2) sub2.appendChild(document.createTextNode(' · '));
        const effSpan = el('span', `eff-badge${state.sortKey === 'gpuEff' ? ' active' : ''}`, `⚡ ${gpuEffStr}`);
        effSpan.title = row.gpuType === 'dGPU' ? tr.effTipDgpu : tr.effTipIgpu;
        sub2.appendChild(effSpan);
      }
      tdGpu.appendChild(sub2);
    }
    trEl.appendChild(tdGpu);

    // Cooling: ONE 0-100 score + sustained combined CPU+GPU thermal budget (⚡ W) + Cool-down drop
    const tdCool = el('td', 'num');
    const coolScope = resolveEffectiveCoolingScope(row);
    const splitVal = getSplitCoolingValue(row);
    const combVal = getCombinedCoolingValue(row);
    const partialSingle = isSingleChipCooling(row);
    const sustainedW = computeSustainedCombinedWatts(row);
    const baseScope = compareBaseRow ? resolveEffectiveCoolingScope(compareBaseRow) : null;
    const baseIsPartial = compareBaseRow ? isSingleChipCooling(compareBaseRow) : false;
    const baseSustainedW = compareBaseRow ? computeSustainedCombinedWatts(compareBaseRow) : null;
    const hasFlags = Array.isArray(row.coolingFlags) && row.coolingFlags.length > 0;
    const appendFlagWarn = (parent) => {
      if (!hasFlags) return;
      const warn = el('span', 'cooling-flag-warn', '⚠');
      const flagNames = tr.labels && tr.labels.coolingFlagNames ? tr.labels.coolingFlagNames : {};
      warn.title = row.coolingFlags.map((f) => flagNames[f] || f).join(' · ');
      parent.appendChild(warn);
    };
    const appendWattsRow = (parent) => {
      if (!(sustainedW >= 1)) return;
      const roundedW = Math.round(sustainedW);
      const wrap = el('div', 'cooling-watts-row');
      const wPill = el('span', `cooling-watts-pill${state.sortKey === 'comboTotalW' ? ' active' : ''}`, `⚡ ${roundedW} ${tr.sortShortPower}`);
      if (!row._isGroup && row.gpuType === 'dGPU' && row.comboCpuAvgW >= 1 && row.comboGpuAvgW >= 1) {
        wPill.title = tr.coolWattsTipDgpu(roundedW, fmtDec(row.comboCpuAvgW, 1), fmtDec(row.comboGpuAvgW, 1));
      } else if (row.gpuType === 'iGPU') {
        wPill.title = tr.coolWattsTipIgpu(roundedW);
      } else {
        wPill.title = tr.coolWattsTipSimple(roundedW);
      }
      wrap.appendChild(wPill);
      if (!baseIsPartial && compareBaseRow && baseSustainedW >= 1) {
        if (isCmpBase) {
          wrap.appendChild(el('span', 'cmp-badge cmp-base', '100%'));
        } else {
          const diffW = Math.round(sustainedW - baseSustainedW);
          if (diffW !== 0) {
            wrap.appendChild(el('span', `cmp-badge ${diffW > 0 ? 'cmp-pos' : 'cmp-neg'}`, `${diffW > 0 ? '+' : '−'}${Math.abs(diffW)} ${tr.sortShortPower}`));
          }
        }
      }
      parent.appendChild(wrap);
    };

    const coolDownTip = row.coolDownCpuC > 0 && row.coolDownGpuC > 0
      ? ` · ${tr.labels.coolDownSplit}: −${Math.round(row.coolDownCpuC)}° / −${Math.round(row.coolDownGpuC)}°`
      : (row.coolDownDropC !== null && row.coolDownDropC !== undefined && row.coolDownDropC > 0
          ? ` · ${tr.labels.coolDown}: −${Math.round(row.coolDownDropC)} °C`
          : '');

    if (coolScope === 'split' && splitVal !== null) {
      const meta = getCoolingScopeMeta('split', tr);
      const pill = el('span', `pill ${coolingPillClass(splitVal)}`, `${Math.round(splitVal)}/100`);
      pill.title = meta.tip + coolDownTip;
      tdCool.appendChild(pill);
      appendFlagWarn(tdCool);
      if (!baseIsPartial && baseScope === 'split') {
        appendCompareBadge(tdCool, splitVal, getSplitCoolingValue(compareBaseRow), isCmpBase);
      }
      appendWattsRow(tdCool);
    } else if (coolScope === 'combined' && combVal !== null) {
      const meta = getCoolingScopeMeta('combined', tr);
      const pill = el('span', `pill ${coolingPillClass(combVal)}`, `${Math.round(combVal)}/100`);
      pill.title = meta.tip + coolDownTip;
      tdCool.appendChild(pill);
      appendFlagWarn(tdCool);
      if (!baseIsPartial && baseScope === 'combined') {
        appendCompareBadge(tdCool, combVal, getCombinedCoolingValue(compareBaseRow), isCmpBase);
      }
      appendWattsRow(tdCool);
      const scopeEl = el('div', 'cooling-scope-tag', meta.label);
      scopeEl.title = meta.tip;
      tdCool.appendChild(scopeEl);
    } else if (partialSingle && row.coolingScore !== null && row.coolingScore !== undefined) {
      const meta = getCoolingScopeMeta(coolScope, tr);
      // Single-chip cooling stays neutral gray (pill-muted) and never compares against full runs.
      const pill = el('span', 'pill pill-muted', `${Math.round(row.coolingScore)}/100`);
      pill.title = meta.tip + coolDownTip;
      tdCool.appendChild(pill);
      appendFlagWarn(tdCool);
      const scopeEl = el('div', 'cooling-scope-tag', meta.label);
      scopeEl.title = meta.tip;
      tdCool.appendChild(scopeEl);
    } else {
      tdCool.appendChild(el('span', 'pill pill-muted', '—'));
    }
    trEl.appendChild(tdCool);

    // Conditions, Tuning (Variant A), Version & Maintenance Tags
    const tdCond = el('td');
    const condWrap = el('div', 'cond-wrap');
    const hasGpuRun = hasGpuScore || coolScope === 'combined';
    if (row.biosMode) condWrap.appendChild(el('span', 'pill pill-muted', row.biosMode));
    if (!row._isGroup) {
      const isBat = row.powerSource === 'Battery';
      condWrap.appendChild(el('span', `pill ${isBat ? 'pill-amber' : 'pill-cyan'}`, isBat ? tr.powerBattery : tr.powerAc));
    }
    if (hasGpuRun && row.gpuType) condWrap.appendChild(el('span', 'pill pill-muted', row.gpuType));
    if (!row._isGroup && row.displayOutput) condWrap.appendChild(el('span', 'pill pill-muted', `🖥 ${formatDisplayOutput(row.displayOutput)}`));
    if (row.benchVersion) condWrap.appendChild(el('span', 'pill pill-ver', `v${row.benchVersion}`));

    if (row._isGroup) {
      if (row._allStock) {
        condWrap.appendChild(el('span', 'pill pill-muted', tr.ocStock));
      } else if (row._allTuned) {
        condWrap.appendChild(el('span', 'pill pill-amber', tr.groupTunedOnly));
      } else {
        condWrap.appendChild(el('span', 'pill pill-amber', tr.groupMixedTuning));
      }
    } else {
      if (row.cpuMaxMhz && row.cpuMaxMhz > 0) condWrap.appendChild(el('span', 'pill pill-amber', `CPU ≤${row.cpuMaxMhz} MHz`));
      if (row.cpuMaxPercent && row.cpuMaxPercent > 0 && row.cpuMaxPercent < 100) condWrap.appendChild(el('span', 'pill pill-amber', `CPU ≤${row.cpuMaxPercent}%`));
      if (row.cpuTurboMode && (/^(?:disabled|off)$/i.test(row.cpuTurboMode.trim()) || /откл|выкл|禁用/i.test(row.cpuTurboMode))) {
        condWrap.appendChild(el('span', 'pill pill-amber', `Turbo: ${row.cpuTurboMode}`));
      }
      if (row.cpuEppPercent !== null && row.cpuEppPercent !== undefined && row.cpuEppPercent >= 65) {
        condWrap.appendChild(el('span', 'pill pill-amber', `EPP ${row.cpuEppPercent}%`));
      }
      if (hasGpuRun) {
        const gpuBadges = formatGpuTuningLabel(row);
        if (gpuBadges.length) {
          gpuBadges.forEach((b) => condWrap.appendChild(el('span', `pill ${b.cls}`, b.text)));
        } else if (row.gpuType === 'dGPU' && !hasTuningTag(row)) {
          condWrap.appendChild(el('span', 'pill pill-muted', tr.ocStock));
        }
        if (row.gpuType === 'iGPU' && row.igpuPowerMode) {
          const igLbl = (tr.modal?.igpuModes && tr.modal.igpuModes[row.igpuPowerMode]) || row.igpuPowerMode;
          const igCls = row.igpuPowerMode === 'Power Saving' ? 'pill-amber' : 'pill-muted';
          condWrap.appendChild(el('span', `pill ${igCls}`, `iGPU: ${igLbl}`));
        }
      }
    }

    if (Array.isArray(row.tags)) {
      collapseDisplayTags(row.tags).forEach((tag) => {
        condWrap.appendChild(el('span', `pill ${TAG_CLASS_MAP[tag] || 'pill-muted'}`, tr.tags[tag] || tag));
      });
    }
    tdCond.appendChild(condWrap);
    trEl.appendChild(tdCond);

    const showBuyCol = hasAnyBuyLinks();
    const thBuy = document.getElementById('thBuy');
    if (thBuy) thBuy.classList.toggle('hidden', !showBuyCol);
    if (showBuyCol) {
      const tdBuy = el('td', 'col-buy');
      const buyInfo = resolveBuyLink(row);
      if (buyInfo) {
        const a = el('a', 'btn-buy', buyInfo.label ? `🛒 ${buyInfo.label} ↗` : tr.buyBtnDefault);
        a.href = buyInfo.url;
        a.target = '_blank';
        a.rel = 'noopener noreferrer sponsored';
        a.addEventListener('click', (ev) => ev.stopPropagation());
        tdBuy.appendChild(a);
      } else {
        tdBuy.appendChild(el('span', 'score-sub', '—'));
      }
      trEl.appendChild(tdBuy);
    }

    tbody.appendChild(trEl);
  });
}

function buildDetailValueNode(label, val, mapDisplayFn = null) {
  const tr = t();
  const wrap = document.createElement('div');
  wrap.className = 'detail-v';
  if (val && typeof val === 'object' && Array.isArray(val._items) && val._items.length >= 2) {
    const summaryText = val._shortLabel
      ? `${val._shortLabel} (${val._various})`
      : tr.variousCount(val._various);
    const toggleBtn = el('button', 'various-toggle-btn');
    toggleBtn.type = 'button';
    const txtSpan = el('span', '', summaryText);
    const chev = el('span', '', '▸');
    toggleBtn.appendChild(txtSpan);
    toggleBtn.appendChild(chev);

    const chipsWrap = el('div', 'various-list hidden');
    for (const opt of val._items) {
      const dispVal = mapDisplayFn ? mapDisplayFn(opt.value) : opt.value;
      const chip = el('button', 'various-chip');
      chip.type = 'button';
      chip.appendChild(el('span', '', dispVal));
      chip.appendChild(el('span', 'various-chip-count', `(${opt.count}) →`));
      chip.addEventListener('click', () => {
        if (opt.entries.length === 1) {
          openDetailModal(opt.entries[0]);
          return;
        }
        const ids = new Set(opt.entries.map((e) => e.id).filter(Boolean));
        closeDetailModal();
        state.view = 'runs';
        document.querySelectorAll('.view-tab').forEach((x) => {
          const active = x.getAttribute('data-view') === 'runs';
          x.classList.toggle('active', active);
          x.setAttribute('aria-selected', active ? 'true' : 'false');
        });
        state.customSlice = { label: `${label}: ${dispVal}`, ids };
        if (opt.entries.some((e) => !isPureStock(e))) {
          state.stockOnlyByView[state.view] = false;
          const chk = document.getElementById('chkStockOnly');
          if (chk) chk.checked = false;
        }
        renderTable();
      });
      chipsWrap.appendChild(chip);
    }

    toggleBtn.addEventListener('click', () => {
      const hidden = chipsWrap.classList.toggle('hidden');
      chev.textContent = hidden ? '▸' : '▾';
    });

    wrap.appendChild(toggleBtn);
    wrap.appendChild(chipsWrap);
    return wrap;
  }
  const textVal = mapDisplayFn && typeof val === 'string' ? mapDisplayFn(val) : String(val);
  wrap.textContent = textVal;
  return wrap;
}

function buildDetailSection(title, rows) {
  const sec = el('div', 'detail-section');
  sec.appendChild(el('h3', '', title));
  const list = el('div', 'detail-list');
  for (const [k, v, mapFn] of rows) {
    if (v === null || v === undefined || v === '') continue;
    list.appendChild(el('div', 'detail-k', k));
    list.appendChild(buildDetailValueNode(k, v, mapFn));
  }
  sec.appendChild(list);
  return sec;
}

function openDetailModal(item) {
  state.selectedItem = item;
  const tr = t();
  const L = tr.labels;

  const titleModel = formatDisplayModelName(item);
  const modalTitleEl = document.getElementById('modalTitle');
  modalTitleEl.replaceChildren();
  appendDisplayModelName(modalTitleEl, titleModel);
  const subParts = [
    item.verified ? `✓ ${tr.verifiedBadge}` : tr.unverifiedBadge,
    item._isGroup
      ? (item._authorCount > 0 ? tr.runsAndAuthors(item._runCount, item._authorCount) : tr.runsCount(item._runCount))
      : [item.submitter ? `@${item.submitter}` : null, fmtDate(item.submittedAt)].filter(Boolean).join(' · '),
    `MagicTray v${item.appVersion} (v${item.benchVersion})`,
  ].filter(Boolean);
  document.getElementById('modalSub').textContent = subParts.join(' • ');

  const body = document.getElementById('modalBody');
  body.replaceChildren();

  const modalScope = resolveEffectiveCoolingScope(item);
  const modalSplitCool = getSplitCoolingValue(item);
  const modalCombCool = getCombinedCoolingValue(item);
  const modalPartialCool = isSingleChipCooling(item) && item.coolingScore !== null && item.coolingScore !== undefined
    ? `${Math.round(item.coolingScore)}/100 (${getCoolingScopeMeta(modalScope, tr).label})`
    : null;
  const modalCoolDownSplit = (item.coolDownCpuC > 0 || item.coolDownGpuC > 0)
    ? `${item.coolDownCpuC > 0 ? `−${Math.round(item.coolDownCpuC)} °C` : '—'} / ${item.coolDownGpuC > 0 ? `−${Math.round(item.coolDownGpuC)} °C` : '—'}`
    : null;
  const modalFanRpm = (item.fan1MaxRpm > 0 || item.fan2MaxRpm > 0)
    ? `${item.fan1MaxRpm > 0 ? Math.round(item.fan1MaxRpm) : '—'} / ${item.fan2MaxRpm > 0 ? Math.round(item.fan2MaxRpm) : '—'} RPM${item.fanPwmMaxPct !== null && item.fanPwmMaxPct !== undefined ? ` (${Math.round(item.fanPwmMaxPct)}%)` : ''}`
    : null;
  const modalSustainedW = computeSustainedCombinedWatts(item);
  let modalWattsText = null;
  if (modalSustainedW >= 1) {
    const roundedW = Math.round(modalSustainedW);
    if (!item._isGroup && item.gpuType === 'dGPU' && item.comboCpuAvgW >= 1 && item.comboGpuAvgW >= 1) {
      modalWattsText = `⚡ ${roundedW} ${tr.sortShortPower} (CPU ${fmtDec(item.comboCpuAvgW, 1)} + GPU ${fmtDec(item.comboGpuAvgW, 1)} ${tr.sortShortPower})`;
    } else if (item.gpuType === 'iGPU') {
      modalWattsText = `⚡ ${roundedW} ${tr.sortShortPower} (${L.coolingWattsPkgNote})`;
    } else {
      modalWattsText = `⚡ ${roundedW} ${tr.sortShortPower}`;
    }
  }
  const modalComboSoakParts = [];
  if (item.comboCpuMedianC > 0 || item.comboGpuMedianC > 0) {
    modalComboSoakParts.push(`CPU ${item.comboCpuMedianC > 0 ? `${Math.round(item.comboCpuMedianC)} °C` : '—'} / GPU ${item.comboGpuMedianC > 0 ? `${Math.round(item.comboGpuMedianC)} °C` : '—'}`);
  }
  if (item.comboStabilityPct !== null && item.comboStabilityPct !== undefined) {
    modalComboSoakParts.push(`${fmtDec(item.comboStabilityPct, 1)}%`);
  }
  if (item.comboCoolDownC > 0) {
    modalComboSoakParts.push(`−${Math.round(item.comboCoolDownC)} °C`);
  }

  body.appendChild(buildDetailSection(tr.secScores, [
    [L.combo, fmtNum(item.comboScore)],
    [L.sc, fmtNum(item.cpuSingleScore)],
    [L.mc, fmtNum(item.cpuMultiScore)],
    [L.gpuScore, fmtNum(item.gpuScore)],
    [L.cooling, modalSplitCool !== null ? `${Math.round(modalSplitCool)}/100` : (modalPartialCool ? null : (modalCombCool !== null ? null : '—'))],
    [L.coolingCombined, modalScope === 'combined' && modalCombCool !== null ? `${Math.round(modalCombCool)}/100` : null],
    [L.coolingSingle, modalPartialCool],
    [L.coolingWatts, modalWattsText],
    [L.coolDownSplit, modalCoolDownSplit],
    [L.coolDown, !modalCoolDownSplit && item.coolDownDropC !== null && item.coolDownDropC !== undefined && item.coolDownDropC > 0 ? `−${Math.round(item.coolDownDropC)} °C` : null],
    [L.fanRpm, modalFanRpm],
    [L.comboSoak, modalComboSoakParts.length > 0 ? modalComboSoakParts.join(' · ') : null],
    [L.coolingFlagsLabel, Array.isArray(item.coolingFlags) && item.coolingFlags.length > 0
      ? item.coolingFlags.map((f) => (L.coolingFlagNames && L.coolingFlagNames[f]) || f).join(' · ')
      : null],
    [L.sampleBreakdown, item._isGroup ? `${item._comboCount} / ${item._cpuCount} / ${item._gpuCount}` : null],
  ]));

  body.appendChild(buildDetailSection(tr.secCpu, [
    [L.cpu, item.cpu],
    [L.tempMedMax, formatMedMaxPair(item.cpuMedianC, item.cpuPeakC, '°C', 0) || '—'],
    [L.startTemp, item.initialCpuC ? `${Math.round(item.initialCpuC)} °C` : '—'],
    [L.powerMedMax, formatMedMaxPair(item.cpuAvgW, item.cpuMaxW, 'W', 1) || '—'],
    [L.clockMedMax, formatMedMaxPair(item.cpuMedianGhz, item.cpuMaxGhz, 'GHz', 2) || '—'],
    [L.cpuBaseGhz, item.cpuBaseGhz > 0 ? `${fmtDec(item.cpuBaseGhz, 2)} GHz` : null],
    [L.efficiencyCpu, computeCpuEff(item) ? fmtEffValue(computeCpuEff(item)) : null],
    [L.cpuStability, item.cpuStabilityPct !== null && item.cpuStabilityPct !== undefined ? `${fmtDec(item.cpuStabilityPct, 1)}%` : null],
    [L.warmupDrop, item.cpuWarmupDropPct !== null && item.cpuWarmupDropPct !== undefined ? `${fmtDec(item.cpuWarmupDropPct, 1)}%` : null],
  ]));

  const modalDgpuVramType = item.gpuType === 'dGPU' ? inferLaptopDgpuVramType(item.gpu) : null;
  const vramDisplay = item.gpuType === 'dGPU'
    ? (item.gpuVramGb ? tr.vramDedicatedModal(item.gpuVramGb, modalDgpuVramType) : '—')
    : tr.vramSharedModal(item.gpuVramGb, item.gpuSharedVramGb);

  const fmtCommon = (val, fallback) => {
    if (val && typeof val === 'object' && Array.isArray(val._items)) return val;
    if (val && typeof val === 'object' && val._various) return tr.variousCount(val._various);
    return val || fallback;
  };
  const fmtCountPairs = (pairs, mapFn) => {
    if (!Array.isArray(pairs) || !pairs.length) return '—';
    return pairs.map(([k, n]) => `${mapFn ? mapFn(k) : k} (${n})`).join(' · ');
  };

  const gpuEffInfo = getEffectiveGpuWattsForEff(item);
  const gpuEffModalVal = computeGpuEff(item);
  const gpuEffBaseLbl = gpuEffInfo.base === 'tgp' ? L.effBaseTgp : (gpuEffInfo.base === 'gt' ? L.effBaseGt : L.effBasePkg);
  const gpuPowerModalBase = formatMedMaxPair(item.gpuAvgW, item.gpuMaxW, 'W', 1) || '—';
  const gpuPowerModalText = item.gpuType === 'iGPU' && item.gpuPkgW >= 1 && (!item.gpuAvgW || Math.abs(item.gpuPkgW - item.gpuAvgW) >= 1)
    ? `${gpuPowerModalBase} (${L.pkgPowerNote(fmtDec(item.gpuPkgW, 1))})`
    : gpuPowerModalBase;
  const onboardDgpuModalVal = item.gpuType === 'dGPU'
    ? null
    : (item._isGroup
        ? fmtCommon(item._onboardDgpuCommon, null)
        : (item.onboardDgpu
            ? `${item.onboardDgpu}${item.onboardDgpuState === 'disabled' ? ` (${L.onboardDgpuDisabled})` : (item.onboardDgpuState === 'idle' ? ` (${L.onboardDgpuIdle})` : '')}`
            : null));

  body.appendChild(buildDetailSection(tr.secGpu, [
    [L.gpu, `${item.gpu} (${item.gpuType})`],
    [L.onboardDgpu, onboardDgpuModalVal],
    [L.vramCap, vramDisplay],
    [L.tempMedMax, formatMedMaxPair(item.gpuMedianC, item.gpuPeakC, '°C', 0) || '—'],
    [L.startTemp, item.initialGpuC ? `${Math.round(item.initialGpuC)} °C` : '—'],
    [L.powerMedMax, gpuPowerModalText],
    [L.tgp, item._isGroup ? fmtCommon(item._tgpCommon, '—') : (item.vbiosTgpW ? `${item.vbiosTgpW} W` : '—')],
    [L.clockMedMax, formatMedMaxPair(item.gpuMedianMhz, item.gpuMaxMhz, 'MHz', 0) || '—'],
    [L.efficiencyGpu, gpuEffModalVal ? `${fmtEffValue(gpuEffModalVal)} (${gpuEffBaseLbl})` : null],
    [L.gpuStability, item.gpuStabilityPct !== null && item.gpuStabilityPct !== undefined ? `${fmtDec(item.gpuStabilityPct, 1)}%` : null],
    [L.warmupDrop, item.gpuWarmupDropPct !== null && item.gpuWarmupDropPct !== undefined ? `${fmtDec(item.gpuWarmupDropPct, 1)}%` : null],
    [L.vramTested, !item._isGroup && item.vramMb ? `${item.vramMb} MB (${item.vramErrors === 0 ? 'OK' : `${item.vramErrors} err`})` : null],
    [L.driver, item._isGroup ? fmtCommon(item._driverCommon, '—') : (item.gpuDriver || '—')],
  ]));

  const ramFull = item._isGroup
    ? fmtCommon(item._ramFullCommon, '—')
    : ([
        item.ramGb ? `${item.ramGb} GB` : null,
        item.ramType,
        item.ramMhz ? `${item.ramMhz} MHz` : null,
        item.ramChannels,
      ].filter(Boolean).join(' · ') || '—');

  body.appendChild(buildDetailSection(tr.secHardware, [
    [L.author, item.submitter ? `@${item.submitter}` : null],
    [L.model, item.laptopModel],
    [L.family, cleanDisplaySystemFamily(item.systemFamily) || '—'],
    [L.ram, ramFull],
    [L.display, item._isGroup ? fmtCommon(item._displayCommon, '—') : (item.displaySpec || '—')],
    [L.os, item._isGroup ? fmtCommon(item._osCommon, '—') : (item.osVersion || '—')],
  ]));

  const fmtIgpuModeVal = (v) => (v ? ((L.igpuModes && L.igpuModes[v]) || v) : null);
  if (item._isGroup) {
    const groupTuning = item._allStock ? tr.ocStock : (item._allTuned ? tr.groupTunedOnly : tr.groupMixedTuning);
    body.appendChild(buildDetailSection(tr.secConditions, [
      [L.bios, item.biosMode || '—'],
      [L.powerSource, fmtCountPairs(item._powerCounts, (k) => (k === 'Battery' ? tr.powerBattery : tr.powerAc))],
      [L.igpuMode, fmtCommon(item._igpuModeCommon, null, fmtIgpuModeVal)],
      [L.preset, fmtCountPairs(item._presetCounts, (k) => `${k} (v${item.benchVersion})`)],
      [L.displayOut, fmtCountPairs(item._displayOutCounts, (k) => formatDisplayOutput(k) || k)],
      [L.groupTuning, groupTuning],
    ]));
  } else {
    const batteryDropText = item.powerSource === 'Battery'
      ? [
          item.batteryDropPct !== null && item.batteryDropPct !== undefined ? `−${item.batteryDropPct}%` : null,
          item.batteryDropWh !== null && item.batteryDropWh !== undefined ? `−${item.batteryDropWh} Wh` : null,
        ].filter(Boolean).join(' / ') || null
      : null;
    const chargerText = item.powerSource !== 'Battery' && item.chargerPowerNote
      ? item.chargerPowerNote
      : null;

    const cpuCapText = [
      item.cpuMaxMhz && item.cpuMaxMhz > 0 ? `≤ ${item.cpuMaxMhz} MHz` : null,
      item.cpuMaxPercent && item.cpuMaxPercent < 100 ? `≤ ${item.cpuMaxPercent}%` : null,
      item.cpuEppPercent !== null && item.cpuEppPercent !== undefined ? `EPP ${item.cpuEppPercent}%` : null,
    ].filter(Boolean).join(' · ') || '—';

    // Show factual GPU-level tuning & clock cap separately; general tags like Undervolt appear in the Tags row below.
    const gpuCapText = item.gpuType === 'dGPU'
      ? (item.gpuClockLimitMhz && item.gpuClockLimitMhz > 0 ? `≤ ${item.gpuClockLimitMhz} MHz` : '—')
      : null;
    const gpuCoreOff = item.gpuCoreOffsetMhz || 0;
    const gpuMemOff = item.gpuMemOffsetMhz || 0;
    const ocText = (gpuCoreOff !== 0 || gpuMemOff !== 0)
      ? `${gpuCoreOff <= 0 && gpuMemOff <= 0 ? '▼' : '▲'} GPU ${fmtSignedOffset(gpuCoreOff, gpuMemOff)}`
      : (item.ocEnabled ? '▲ GPU OC' : tr.ocStock);

    body.appendChild(buildDetailSection(tr.secConditions, [
      [L.bios, item.biosMode || '—'],
      [L.powerSource, item.powerSource === 'Battery' ? tr.powerBattery : tr.powerAc],
      [L.charger, chargerText],
      [L.batteryDrop, batteryDropText],
      [L.displayOut, formatDisplayOutput(item.displayOutput) || '—'],
      [L.powerPlan, item.powerPlan || '—'],
      [L.igpuMode, fmtIgpuModeVal(item.igpuPowerMode)],
      [L.turbo, item.cpuTurboMode || '—'],
      [L.cpuCap, cpuCapText],
      [L.gpuCap, gpuCapText],
      [L.gpuOc, ocText],
      [L.preset, `${item.preset} (v${item.benchVersion})${item.appVersion ? ` · MagicTray v${item.appVersion}` : ''}`],
      [L.tags, Array.isArray(item.tags) && item.tags.length ? collapseDisplayTags(item.tags).map((tg) => tr.tags[tg] || tg).join(', ') : '—'],
    ]));
  }

  const mapVbs = (v) => (v === 'On' ? L.vbsOn : (v === 'Off' ? L.vbsOff : v));
  const vbsDisplay = item._isGroup
    ? fmtCommon(item._vbsCommon, null)
    : (item.vbsHvci === 'On' ? L.vbsOn : (item.vbsHvci === 'Off' ? L.vbsOff : null));
  const extendedRows = [
    [L.cpuTopology, item._isGroup ? fmtCommon(item._cpuTopoCommon, null) : (item.cpuTopology || null)],
    [L.ramFormFactor, item._isGroup ? fmtCommon(item._ramFormCommon, null) : (item.ramFormFactor || null)],
    [L.storage, item._isGroup ? fmtCommon(item._storageCommon, null) : (item.storageSummary || item.ssdModel || null)],
    [L.panelInfo, item._isGroup ? fmtCommon(item._panelCommon, null) : (item.panelInfo || null)],
    [L.supportedHz, item._isGroup ? fmtCommon(item._hzCommon, null) : (item.supportedRefreshRates || null)],
    [L.biosVersion, item._isGroup ? fmtCommon(item._biosVerCommon, null) : (item.biosVersion || null)],
    [L.batteryDesign, item._isGroup ? fmtCommon(item._batWhCommon, null) : (item.batteryDesignWh ? `${item.batteryDesignWh} Wh` : null)],
    [L.wifi, item._isGroup ? fmtCommon(item._wifiCommon, null) : (item.wifiAdapter || null)],
    [L.vbsHvci, vbsDisplay, mapVbs],
  ].filter(([, v]) => v !== null && v !== undefined && v !== '');

  if (extendedRows.length > 0) {
    const details = document.createElement('details');
    details.className = 'modal-spoiler';
    const summary = document.createElement('summary');
    summary.textContent = L.spoilerHardware;
    details.appendChild(summary);
    const list = document.createElement('div');
    list.className = 'detail-list modal-spoiler-list';
    for (const [k, v, mapFn] of extendedRows) {
      const kEl = document.createElement('div');
      kEl.className = 'detail-k';
      kEl.textContent = k;
      list.appendChild(kEl);
      list.appendChild(buildDetailValueNode(k, v, mapFn));
    }
    details.appendChild(list);
    body.appendChild(details);
  }

  const btnGroupRuns = document.getElementById('btnShowGroupRuns');
  if (btnGroupRuns) {
    if (item._isGroup && item._runCount > 0) {
      btnGroupRuns.textContent = tr.showGroupRunsBtn(item._runCount);
      btnGroupRuns.classList.remove('hidden');
    } else {
      btnGroupRuns.classList.add('hidden');
    }
  }

  const modalBuyLink = document.getElementById('modalBuyLink');
  if (modalBuyLink) {
    const buyInfo = resolveBuyLink(item);
    if (buyInfo) {
      modalBuyLink.href = buyInfo.url;
      modalBuyLink.textContent = buyInfo.label ? `🛒 ${buyInfo.label} ↗` : tr.buyBtnDefault;
      modalBuyLink.classList.remove('hidden');
    } else {
      modalBuyLink.classList.add('hidden');
    }
  }

  const issueLink = document.getElementById('modalIssueLink');
  if (item.issueUrl && /^https:\/\/github\.com\//i.test(item.issueUrl)) {
    issueLink.href = item.issueUrl;
    issueLink.classList.remove('hidden');
  } else {
    issueLink.classList.add('hidden');
  }

  document.getElementById('detailModal').classList.remove('hidden');
  syncUrlForModal(item);
}

function closeDetailModal() {
  document.getElementById('detailModal').classList.add('hidden');
  state.selectedItem = null;
  syncUrlForModal(null);
}

function buildDirectShareUrl(item) {
  const base = `${window.location.origin}${window.location.pathname}`;
  if (!item) return base;
  const params = new URLSearchParams();
  if (item._isGroup && item._groupKey) {
    params.set('median', item._groupKey);
  } else if (item.id) {
    params.set('run', item.id);
  }
  const qs = params.toString();
  return qs ? `${base}?${qs}` : base;
}

function syncUrlForModal(item) {
  try {
    const targetUrl = buildDirectShareUrl(item);
    window.history.replaceState(null, '', targetUrl);
  } catch {
    // Ignore history API restrictions on file:// origins
  }
}

async function copyTextToClipboard(text) {
  if (navigator.clipboard && window.isSecureContext) {
    try {
      await navigator.clipboard.writeText(text);
      return true;
    } catch {
      // Fall through to execCommand fallback
    }
  }
  try {
    const ta = document.createElement('textarea');
    ta.value = text;
    ta.setAttribute('readonly', '');
    ta.style.position = 'fixed';
    ta.style.left = '-9999px';
    document.body.appendChild(ta);
    ta.select();
    const ok = document.execCommand('copy');
    document.body.removeChild(ta);
    return ok;
  } catch {
    return false;
  }
}

function buildCopySummaryText(item) {
  const shareUrl = buildDirectShareUrl(item);
  const vramT = item.gpuType === 'dGPU' ? inferLaptopDgpuVramType(item.gpu) : null;
  const vramStr = item.gpuVramGb ? ` ${item.gpuVramGb}GB${vramT ? ` ${vramT}` : ''}` : '';
  const combW = computeSustainedCombinedWatts(item);
  const wattsSuffix = combW >= 1 ? ` (⚡ ${Math.round(combW)}W)` : '';
  const coolPart = item.coolingScore !== null && item.coolingScore !== undefined
    ? `${item.coolingScore}/100${wattsSuffix}`
    : (item.combinedCoolingScore !== null && item.combinedCoolingScore !== undefined ? `${item.combinedCoolingScore}/100${wattsSuffix}` : '—');
  const parts = [
    `${formatDisplayModelName(item)} | ${formatDisplayCpuName(item.cpu)} | ${item.gpu} (${item.gpuType}${vramStr})`,
    `Combo: ${fmtNum(item.comboScore)} | SC: ${fmtNum(item.cpuSingleScore)} | MC: ${fmtNum(item.cpuMultiScore)} | GPU: ${fmtNum(item.gpuScore)} | Cooling: ${coolPart}`,
    `CPU: ${formatMedMaxPair(item.cpuMedianGhz, item.cpuMaxGhz, 'GHz', 2) || '—'} · ${formatMedMaxPair(item.cpuAvgW, item.cpuMaxW, 'W', 1) || '—'} · ${formatMedMaxPair(item.cpuMedianC, item.cpuPeakC, '°C', 0) || '—'}`,
    `GPU: ${formatMedMaxPair(item.gpuMedianMhz, item.gpuMaxMhz, 'MHz', 0) || '—'} · ${formatMedMaxPair(item.gpuAvgW, item.gpuMaxW, 'W', 1) || '—'} · ${formatMedMaxPair(item.gpuMedianC, item.gpuPeakC, '°C', 0) || '—'}`,
    `MagicTray Benchmark · ${shareUrl}`,
  ];
  return parts.join('\n');
}

function wireEvents() {
  document.querySelectorAll('.lang-btn').forEach((btn) => {
    btn.addEventListener('click', () => {
      const lang = btn.getAttribute('data-lang');
      if (!I18N[lang]) return;
      state.lang = lang;
      localStorage.setItem('mt_lb_lang', lang);
      closeColPopover();
      applyTranslations();
      populateTopSelects();
      renderKpis();
      renderTable();
      if (state.selectedItem) openDetailModal(state.selectedItem);
    });
  });

  document.getElementById('btnTheme').addEventListener('click', () => {
    state.theme = state.theme === 'dark' ? 'light' : 'dark';
    localStorage.setItem('mt_lb_theme', state.theme);
    applyTheme();
  });

  document.querySelectorAll('.view-tab').forEach((tab) => {
    tab.addEventListener('click', () => {
      state.view = tab.getAttribute('data-view') || 'runs';
      document.querySelectorAll('.view-tab').forEach((x) => {
        const active = x === tab;
        x.classList.toggle('active', active);
        x.setAttribute('aria-selected', active ? 'true' : 'false');
      });
      const chkStock = document.getElementById('chkStockOnly');
      if (chkStock) chkStock.checked = Boolean(state.stockOnlyByView[state.view]);
      renderTable();
    });
  });

  document.getElementById('selBrand')?.addEventListener('change', () => {
    populateTopSelects();
    renderTable();
  });
  ['inpSearch', 'selModel', 'selGpuType', 'chkStockOnly', 'chkVerifiedOnly'].forEach((id) => {
    const node = document.getElementById(id);
    if (!node) return;
    node.addEventListener(id === 'inpSearch' ? 'input' : 'change', () => {
      if (id === 'chkStockOnly') state.stockOnlyByView[state.view] = node.checked;
      renderTable();
    });
  });
  document.getElementById('selBenchVer')?.addEventListener('change', (ev) => {
    state.colFilters.ver = ev.target.value || 'all';
    renderTable();
  });

  document.getElementById('btnResetFilters').addEventListener('click', () => {
    document.getElementById('inpSearch').value = '';
    const selBrand = document.getElementById('selBrand');
    if (selBrand) selBrand.value = 'all';
    const selModel = document.getElementById('selModel');
    if (selModel) selModel.value = 'all';
    document.getElementById('selGpuType').value = 'all';
    const selVer = document.getElementById('selBenchVer');
    if (selVer) selVer.value = 'all';
    state.stockOnlyByView = { runs: false, models: true };
    document.getElementById('chkStockOnly').checked = state.view === 'models';
    document.getElementById('chkVerifiedOnly').checked = false;
    state.compareKey = null;
    state.customSlice = null;
    Object.keys(state.colFilters).forEach((k) => {
      state.colFilters[k] = k === 'tags' ? [] : 'all';
    });
    closeColPopover();
    populateTopSelects();
    renderTable();
  });

  document.querySelectorAll('.th-filter-btn').forEach((btn) => {
    btn.addEventListener('click', (ev) => {
      ev.stopPropagation();
      openColPopover(btn.getAttribute('data-popover'), btn);
    });
  });

  const leaderCard = document.getElementById('kpiLeaderCard');
  if (leaderCard) {
    const openLeader = () => {
      if (state.leaderEntry) openDetailModal(state.leaderEntry);
    };
    leaderCard.addEventListener('click', openLeader);
    leaderCard.addEventListener('keydown', (ev) => {
      if (ev.key === 'Enter' || ev.key === ' ') {
        ev.preventDefault();
        openLeader();
      }
    });
  }

  [
    ['kpiTopCpuBtn', 'cpu'],
    ['kpiTopGpuBtn', 'gpu'],
    ['kpiEffCpuBtn', 'effCpu'],
    ['kpiEffGpuBtn', 'effGpu'],
  ].forEach(([id, key]) => {
    document.getElementById(id)?.addEventListener('click', () => {
      const target = state.quadLeaders?.[key];
      if (target) openDetailModal(target);
    });
  });

  document.querySelectorAll('.lb-table thead th.sortable').forEach((th) => {
    th.addEventListener('click', (ev) => {
      if (ev.target && ev.target.closest && ev.target.closest('.th-filter-btn')) return;
      const key = th.getAttribute('data-sort');
      if (!key) return;
      const isSameColSubSort = (key === 'cpuMultiScore' && CPU_SORT_KEYS.has(state.sortKey))
        || (key === 'gpuScore' && GPU_SORT_KEYS.has(state.sortKey))
        || (key === 'coolingScore' && COOLING_SORT_KEYS.has(state.sortKey));
      if (state.sortKey === key || isSameColSubSort) {
        state.sortDir = state.sortDir === 'desc' ? 'asc' : 'desc';
      } else {
        state.sortKey = key;
        state.sortDir = key === 'laptopModel' ? 'asc' : 'desc';
      }
      renderTable();
    });
  });

  document.addEventListener('click', (ev) => {
    const pop = document.getElementById('colPopover');
    if (pop && !pop.classList.contains('hidden') && !pop.contains(ev.target)) {
      closeColPopover();
    }
  });

  document.getElementById('btnCloseModal').addEventListener('click', closeDetailModal);
  document.getElementById('detailModal').addEventListener('click', (ev) => {
    if (ev.target === ev.currentTarget) closeDetailModal();
  });

  const submitModal = document.getElementById('submitModal');
  const closeSubmitModal = () => submitModal?.classList.add('hidden');
  document.getElementById('btnOpenSubmitModal')?.addEventListener('click', () => {
    submitModal?.classList.remove('hidden');
  });
  document.getElementById('btnCloseSubmitModal')?.addEventListener('click', closeSubmitModal);
  submitModal?.addEventListener('click', (ev) => {
    if (ev.target === ev.currentTarget) closeSubmitModal();
  });

  document.addEventListener('keydown', (ev) => {
    if (ev.key === 'Escape') {
      closeColPopover();
      if (state.selectedItem) closeDetailModal();
      closeSubmitModal();
    }
  });

  document.getElementById('btnShowGroupRuns')?.addEventListener('click', () => {
    const grp = state.selectedItem;
    if (!grp || !grp._isGroup) return;
    closeDetailModal();
    state.view = 'runs';
    document.querySelectorAll('.view-tab').forEach((x) => {
      const active = x.getAttribute('data-view') === 'runs';
      x.classList.toggle('active', active);
      x.setAttribute('aria-selected', active ? 'true' : 'false');
    });
    const selBrand = document.getElementById('selBrand');
    if (selBrand) selBrand.value = 'all';
    populateTopSelects();
    const selModel = document.getElementById('selModel');
    if (selModel && grp.laptopModel) selModel.value = getModelFilterKey(grp);
    const selGpu = document.getElementById('selGpuType');
    if (selGpu && !grp._cpuOnlyGroup && grp.gpuType) selGpu.value = grp.gpuType;
    state.colFilters.bios = grp.biosMode || 'all';
    state.colFilters.ver = grp.benchVersion ? String(grp.benchVersion) : 'all';
    state.compareKey = null;
    renderTable();
  });

  document.getElementById('btnCopyLink')?.addEventListener('click', async () => {
    if (!state.selectedItem) return;
    const btn = document.getElementById('btnCopyLink');
    const ok = await copyTextToClipboard(buildDirectShareUrl(state.selectedItem));
    if (ok && btn) {
      btn.textContent = t().linkCopied;
      setTimeout(() => { btn.textContent = t().modalCopyLink; }, 1400);
    }
  });

  document.getElementById('btnCopySummary').addEventListener('click', async () => {
    if (!state.selectedItem) return;
    const btn = document.getElementById('btnCopySummary');
    const ok = await copyTextToClipboard(buildCopySummaryText(state.selectedItem));
    if (ok && btn) {
      btn.textContent = t().copied;
      setTimeout(() => { btn.textContent = t().modalCopy; }, 1400);
    }
  });
}

function tryOpenFromUrlParams() {
  const params = new URLSearchParams(window.location.search);
  const runId = params.get('run');
  const medianKey = params.get('median');
  if (runId) {
    const found = state.entries.find((e) => e.id === runId);
    if (!found) return;
    if (!isPureStock(found)) {
      state.stockOnlyByView.runs = false;
      const chk = document.getElementById('chkStockOnly');
      if (chk) chk.checked = false;
    }
    state.view = 'runs';
    document.querySelectorAll('.view-tab').forEach((x) => {
      const active = x.getAttribute('data-view') === 'runs';
      x.classList.toggle('active', active);
      x.setAttribute('aria-selected', active ? 'true' : 'false');
    });
    renderTable();
    openDetailModal(found);
    return;
  }
  if (medianKey) {
    state.view = 'models';
    document.querySelectorAll('.view-tab').forEach((x) => {
      const active = x.getAttribute('data-view') === 'models';
      x.classList.toggle('active', active);
      x.setAttribute('aria-selected', active ? 'true' : 'false');
    });
    const chkInit = document.getElementById('chkStockOnly');
    if (chkInit) chkInit.checked = Boolean(state.stockOnlyByView.models);
    let groups = buildModelMedians(getFilteredEntries());
    let grp = groups.find((g) => g._groupKey === medianKey);
    if (!grp) {
      const chk = document.getElementById('chkStockOnly');
      if (chk && chk.checked) {
        chk.checked = false;
        state.stockOnlyByView.models = false;
        groups = buildModelMedians(getFilteredEntries());
        grp = groups.find((g) => g._groupKey === medianKey);
      }
    }
    renderTable();
    if (grp) openDetailModal(grp);
  }
}

async function init() {
  applyTheme();
  applyTranslations();
  wireEvents();
  try {
    const [resp, buyResp, catalogResp] = await Promise.all([
      fetch('./data/entries.json', { cache: 'no-cache' }),
      fetch('./data/buy-links.json', { cache: 'no-cache' }).catch(() => null),
      fetch('./data/model-catalog.json', { cache: 'no-cache' }).catch(() => null),
    ]);
    if (resp.ok) {
      const data = await resp.json();
      if (data && Array.isArray(data.entries)) {
        state.entries = data.entries;
        state.updatedAt = data.updatedAt || null;
      }
    }
    if (catalogResp && catalogResp.ok) {
      const catData = await catalogResp.json();
      const rawModels = catData && typeof catData.models === 'object' && catData.models ? catData.models : {};
      const normalizedModels = {};
      for (const [k, v] of Object.entries(rawModels)) {
        if (!k || typeof v !== 'string' || !v.trim()) continue;
        normalizedModels[k.trim().toLowerCase()] = v.trim();
      }
      state.modelCatalog = normalizedModels;
    }
    if (buyResp && buyResp.ok) {
      const buyData = await buyResp.json();
      const rawLinks = buyData && typeof buyData.links === 'object' && buyData.links ? buyData.links : {};
      const normalized = {};
      for (const [k, v] of Object.entries(rawLinks)) {
        if (!k || !v) continue;
        const url = typeof v === 'string' ? v : v.url;
        const label = typeof v === 'object' && typeof v.label === 'string' ? v.label.trim() : '';
        if (typeof url === 'string' && /^https?:\/\//i.test(url)) {
          normalized[k.trim().toLowerCase()] = { url: url.trim(), label };
        }
      }
      state.buyLinks = normalized;
    }
  } catch {
    // Keep empty state cleanly if offline/local file://
  }
  populateTopSelects();
  renderKpis();
  renderTable();
  tryOpenFromUrlParams();
}

init();
