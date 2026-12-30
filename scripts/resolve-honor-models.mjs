// Copyright (c) MagicTray Contributors. Licensed under GPL-3.0.
// Automatic marketing model-name resolver using the official public HONOR support catalog.

import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const LAPTOP_PRODUCT_ID = 'CMCG10000120';
const FETCH_CONCURRENCY = 6;
const REQUEST_TIMEOUT_MS = 12_000;

const SUPPORT_ENDPOINTS = [
  {
    label: 'AP-RU',
    baseUrl: 'https://selfservice-ap.honor.com/ccpcmd/services/dispatch/secured/CCPC/EN',
    countryCode: 'UZ',
    language: 'ru',
    siteCode: 'ru_UZ_X',
  },
  {
    label: 'CN',
    baseUrl: 'https://selfservice-cn.honor.com/ccpcmd/services/dispatch/secured/CCPC/EN',
    countryCode: 'CN',
    language: 'zh-cn',
    siteCode: 'zh_CN_X',
  },
  {
    label: 'EU-EN',
    baseUrl: 'https://selfservice-eu.honor.com/ccpcmd/services/dispatch/secured/CCPC/EN',
    countryCode: 'GB',
    language: 'en',
    siteCode: 'en_GB_X',
  },
];

function parseArgs(argv) {
  const opts = {
    entriesPath: 'leaderboard/data/entries.json',
    catalogPath: 'leaderboard/data/model-catalog.json',
    refresh: false,
  };
  for (let i = 0; i < argv.length; i++) {
    const a = argv[i];
    if (a === '--entries' && argv[i + 1]) {
      opts.entriesPath = argv[++i];
    } else if (a === '--catalog' && argv[i + 1]) {
      opts.catalogPath = argv[++i];
    } else if (a === '--refresh') {
      opts.refresh = true;
    }
  }
  return opts;
}

export function isHonorEntry(entry) {
  const text = `${entry?.laptopModel || ''} ${entry?.systemFamily || ''}`.trim();
  return /\bhonor\b/i.test(text);
}

export function extractModelCode(laptopModel) {
  const raw = String(laptopModel || '').trim();
  if (!raw) return '';
  const stripped = raw.replace(/^honor\s+/i, '').trim();
  return stripped.toUpperCase();
}

export function entryHasDgpu(entry) {
  return entry?.gpuType === 'dGPU' || Boolean(entry?.onboardDgpu);
}

export function extractModelCpuTier(cpuName) {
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

export function makeCatalogKey(laptopModel, hasDgpu, cpuName = '') {
  const base = String(laptopModel || '').trim().toLowerCase();
  if (!base) return '';
  const gpuTag = hasDgpu ? 'dgpu' : 'igpu';
  const tier = extractModelCpuTier(cpuName);
  return tier ? `${base}|${gpuTag}|${tier}` : `${base}|${gpuTag}`;
}

function escapeRegex(s) {
  return s.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
}

function buildCodeRegex(code) {
  if (!code) return null;
  if (code.endsWith('XX') && code.length >= 5) {
    const prefix = code.slice(0, -2);
    return new RegExp(`(?<![A-Z0-9])${escapeRegex(prefix)}[A-Z0-9]+(?![A-Z0-9])`, 'i');
  }
  return new RegExp(`(?<![A-Z0-9])${escapeRegex(code)}(?![A-Z0-9])`, 'i');
}

function hasDgpuMarker(text) {
  return /HUNTER|独显|RTX\s*\d|\bdGPU\b/i.test(text);
}

function hasUmaMarker(text) {
  return /\bUMA\b|集显/i.test(text) && !hasDgpuMarker(text);
}

function extractCpuTokens(cpuName) {
  const src = String(cpuName || '').toUpperCase().replace(/UITRA/g, 'ULTRA');
  const tokens = new Set();

  // Specific model numbers (e.g., 285H, 155H, 338H, 8845HS, 7840HS, 13420H)
  for (const m of src.matchAll(/\b(\d{3,4}(?:H|HS|HX|U|P|V)?)\b/g)) {
    const t = m[1];
    if (t.length >= 3 && !/^(14|15|16|1000|202\d|10|11)$/.test(t)) {
      tokens.add(t);
    }
  }
  // Series tiers
  if (/ULTRA\s*X?\s*9/.test(src)) tokens.add('ULTRA9');
  else if (/ULTRA\s*X?\s*7/.test(src)) tokens.add('ULTRA7');
  else if (/ULTRA\s*X?\s*5/.test(src)) tokens.add('ULTRA5');
  else if (/\bI9\b/.test(src)) tokens.add('I9');
  else if (/\bI7\b/.test(src)) tokens.add('I7');
  else if (/\bI5\b/.test(src)) tokens.add('I5');
  else if (/\bI3\b/.test(src)) tokens.add('I3');
  if (/RYZEN\s*9|\bR9\b/.test(src)) tokens.add('R9');
  else if (/RYZEN\s*7|\bR7\b/.test(src)) tokens.add('R7');
  else if (/RYZEN\s*5|\bR5\b/.test(src)) tokens.add('R5');

  return tokens;
}

function extractDiagonalFromPanel(panelInfo) {
  const m = String(panelInfo || '').match(/(\d{1,2}(?:\.\d)?)\s*"/);
  if (!m) return null;
  const inches = Number.parseFloat(m[1]);
  if (!Number.isFinite(inches) || inches < 10 || inches > 18.5) return null;
  if (inches <= 14.7) return '14';
  if (inches <= 15.7) return '15';
  if (inches <= 16.6) return '16';
  return String(Math.round(inches));
}

export function extractCleanMarketingName(rawName) {
  if (!rawName || typeof rawName !== 'string') return null;

  let s = rawName
    .replace(/荣耀\s*MagicBook/gi, 'HONOR MagicBook')
    .replace(/荣耀笔记本/g, 'HONOR MagicBook')
    .replace(/HUNTER版/gi, 'HUNTER')
    .replace(/锐龙版/g, ' ')
    .replace(/（[^）]*）/g, ' ')
    .replace(/\([^)]*\)/g, ' ');

  // Normalize glued series numbers
  s = s
    .replace(/\bPro(1[3-8])\b/gi, 'Pro $1')
    .replace(/\bX(1[3-8])\b/gi, 'X $1')
    .replace(/\bArt(1[3-8])\b/gi, 'Art $1');

  // Trim everything starting from the first hardware spec token (allow glued digits like Ultra7 / U5 / R7)
  const cutoffRe = /\b(?:1[3-8]\s*(?:inch|吋|英寸)|2\.5K|2\.8K|3K|3\.1K|MTL|RPL|ARL|PTL|Intel|AMD|Core|(?:Ultra|UItra)\s*\d*|U[579]\d*|i[3579]\d*|R[579]\d*|Ryzen|RTX\s*\d*|UMA|SSD|WIN\d+|\d+\s*GB|\d+\s*G\+|\d+\s*TB|\d+\s*T\b)|吋|英寸|集显|独显|极客版/i;
  const cutoffIdx = s.search(cutoffRe);
  if (cutoffIdx > 0) {
    s = s.slice(0, cutoffIdx);
  }

  s = s
    .replace(/[-–—_,+/]+$/g, '')
    .replace(/\s+/g, ' ')
    .trim();

  // Normalize "2025 HUNTER" -> "HUNTER 2025" for consistent ordering across regions
  s = s.replace(/\b(20\d{2})\s+(HUNTER)\b/i, '$2 $1');

  if (!s || /^HONOR\s+MagicBook$/i.test(s) || s.length <= 'HONOR MagicBook'.length) {
    return null;
  }
  return s;
}

export function resolveHonorEntry(catalogItems, entry) {
  const code = extractModelCode(entry?.laptopModel);
  const codeRe = buildCodeRegex(code);
  if (!codeRe) return null;

  const hasDgpu = entryHasDgpu(entry);
  const cpuTokens = extractCpuTokens(entry?.cpu);
  const diag = extractDiagonalFromPanel(entry?.panelInfo);

  let best = null;
  for (const item of catalogItems) {
    const desc = [item.displayName, item.productName, item.backName].filter(Boolean).join(' ');
    if (!codeRe.test(desc)) continue;

    const cleanName = extractCleanMarketingName(item.displayName || item.productName || '');
    if (!cleanName) continue;

    const itemIsDgpu = hasDgpuMarker(desc);
    const itemIsUma = hasUmaMarker(desc);
    const itemCpuTokens = extractCpuTokens(desc);
    let score = 0;

    // Exact code match gets a small edge over wildcard match
    const exactCodeRe = new RegExp(`(?<![A-Z0-9])${escapeRegex(code)}(?![A-Z0-9])`, 'i');
    if (exactCodeRe.test(desc)) score += 20;

    // dGPU vs UMA alignment
    if (hasDgpu) {
      if (itemIsDgpu) score += 60;
      else if (itemIsUma) score -= 50;
    } else {
      if (itemIsUma) score += 60;
      else if (itemIsDgpu) score -= 50;
    }

    // CPU token alignment
    let cpuOverlap = 0;
    for (const tok of cpuTokens) {
      if (itemCpuTokens.has(tok)) cpuOverlap++;
    }
    if (cpuOverlap > 0) score += Math.min(30, cpuOverlap * 15);

    // Diagonal alignment
    if (diag) {
      if (new RegExp(`\\b${diag}\\b`).test(cleanName)) score += 15;
    }

    // Avoid Geek Edition (极客版) when a mainline model exists
    if (/极客版/.test(desc)) score -= 25;

    // Prefer AP-RU / EU-EN over CN, except when dGPU model lacks HUNTER label in AP-RU/EU-EN
    const isLatinRegion = item.endpoint === 'AP-RU' || item.endpoint === 'EU-EN';
    if (isLatinRegion) {
      if (!hasDgpu || itemIsDgpu) score += 10;
    }

    // Bonus when the cleaned name explicitly carries HUNTER for dGPU entries
    if (hasDgpu && /\bHUNTER\b/i.test(cleanName)) score += 12;

    if (!best || score > best.score) {
      best = { score, cleanName, raw: item.displayName, endpoint: item.endpoint };
    }
  }

  return best ? best.cleanName : null;
}

async function fetchJsonp(url) {
  const res = await fetch(url, { signal: AbortSignal.timeout(REQUEST_TIMEOUT_MS) });
  if (!res.ok) throw new Error(`HTTP ${res.status}`);
  const txt = await res.text();
  const s = txt.indexOf('(');
  const e = txt.lastIndexOf(')');
  if (s < 0 || e <= s) throw new Error('Invalid JSONP response');
  return JSON.parse(txt.slice(s + 1, e));
}

async function runWithConcurrency(items, limit, worker) {
  const results = [];
  let idx = 0;
  const runners = Array.from({ length: Math.min(limit, items.length) }, async () => {
    while (idx < items.length) {
      const cur = idx++;
      results[cur] = await worker(items[cur]);
    }
  });
  await Promise.all(runners);
  return results;
}

async function fetchEndpointCatalog(endpoint) {
  const query = (params) => {
    const q = new URLSearchParams({
      ...params,
      areaCode: endpoint.countryCode,
      langCode: endpoint.language,
      channelCode: 'HONOR',
      countryCode: endpoint.countryCode,
      country: endpoint.countryCode,
      language: endpoint.language,
      siteCode: endpoint.siteCode,
      jsonp: 'callback',
    });
    return `${endpoint.baseUrl}/ccpc/queryNewCommodityList/1000?${q}`;
  };

  const lv3 = await fetchJsonp(query({ productLevel: 'lv3', productId: LAPTOP_PRODUCT_ID }));
  const series = lv3?.responseData?.productList || [];
  const all = [];

  await runWithConcurrency(series, FETCH_CONCURRENCY, async (ser) => {
    if (!ser?.productId) return;
    try {
      const lv5 = await fetchJsonp(query({ productLevel: 'lv5', productId: ser.productId }));
      const list = lv5?.responseData?.productList || [];
      for (const p of list) {
        all.push({
          endpoint: endpoint.label,
          displayName: p.displayName || '',
          productName: p.productName || '',
          backName: p.backName || '',
        });
      }
    } catch {
      // Skip a single failing series gracefully.
    }
  });

  return all;
}

async function loadAllCatalogItems() {
  const settled = await Promise.allSettled(SUPPORT_ENDPOINTS.map(fetchEndpointCatalog));
  const items = [];
  for (let i = 0; i < settled.length; i++) {
    const r = settled[i];
    if (r.status === 'fulfilled') {
      console.log(`Catalog ${SUPPORT_ENDPOINTS[i].label}: ${r.value.length} item(s)`);
      items.push(...r.value);
    } else {
      console.warn(`Catalog ${SUPPORT_ENDPOINTS[i].label} failed: ${r.reason?.message || r.reason}`);
    }
  }
  return items;
}

async function main() {
  const opts = parseArgs(process.argv.slice(2));
  if (!fs.existsSync(opts.entriesPath)) {
    throw new Error(`Entries file not found: ${opts.entriesPath}`);
  }

  const store = JSON.parse(fs.readFileSync(opts.entriesPath, 'utf8'));
  const entries = Array.isArray(store?.entries) ? store.entries : [];

  let existing = { schemaVersion: 1, updatedAt: null, models: {} };
  if (fs.existsSync(opts.catalogPath)) {
    try {
      const parsed = JSON.parse(fs.readFileSync(opts.catalogPath, 'utf8'));
      if (parsed && typeof parsed.models === 'object' && parsed.models) {
        existing = parsed;
      }
    } catch {
      // Start fresh if malformed.
    }
  }

  const prevModels = { ...existing.models };
  const nextModels = opts.refresh ? {} : { ...existing.models };

  const uniqueTargets = new Map();
  for (const e of entries) {
    if (!isHonorEntry(e)) continue;
    const rawModel = String(e?.laptopModel || '').trim();
    if (!rawModel) continue;
    const key = makeCatalogKey(rawModel, entryHasDgpu(e), e.cpu);
    if (!uniqueTargets.has(key)) {
      uniqueTargets.set(key, e);
    }
  }

  const pending = [];
  for (const [key, entry] of uniqueTargets.entries()) {
    if (opts.refresh || !nextModels[key]) {
      pending.push([key, entry]);
    }
  }

  if (pending.length === 0) {
    console.log('Model catalog is already up to date (0 pending HONOR models).');
    return;
  }

  const catalogItems = await loadAllCatalogItems();
  if (catalogItems.length === 0) {
    console.warn('No catalog items fetched from HONOR endpoints; keeping existing model-catalog.json.');
    return;
  }

  let resolvedCount = 0;
  for (const [key, entry] of pending) {
    const cleanName = resolveHonorEntry(catalogItems, entry);
    if (cleanName) {
      nextModels[key] = cleanName;
      resolvedCount++;
      console.log(`Resolved: ${key} -> ${cleanName}`);
    } else if (prevModels[key] && !nextModels[key]) {
      nextModels[key] = prevModels[key];
      console.warn(`Kept cached: ${key} -> ${prevModels[key]}`);
    } else {
      console.warn(`Unresolved: ${key}`);
    }
  }

  // Sort keys deterministically so diffs stay clean.
  const sortedModels = {};
  for (const k of Object.keys(nextModels).sort((a, b) => a.localeCompare(b))) {
    sortedModels[k] = nextModels[k];
  }

  if (JSON.stringify(sortedModels) === JSON.stringify(prevModels)) {
    console.log(`No catalog changes (${resolvedCount} resolved).`);
    return;
  }

  const output = {
    schemaVersion: 1,
    updatedAt: new Date().toISOString(),
    models: sortedModels,
  };
  fs.mkdirSync(path.dirname(opts.catalogPath), { recursive: true });
  fs.writeFileSync(opts.catalogPath, `${JSON.stringify(output, null, 2)}\n`, 'utf8');
  console.log(`Saved ${opts.catalogPath} (${Object.keys(sortedModels).length} model(s)).`);
}

if (process.argv[1] && path.resolve(process.argv[1]) === path.resolve(fileURLToPath(import.meta.url))) {
  main().catch((err) => {
    console.error(err?.message || err);
    process.exitCode = 1;
  });
}
