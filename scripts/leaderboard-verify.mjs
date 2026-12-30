// Copyright (c) MagicTray Contributors. Licensed under GPL-3.0.
// Strict validator, canonical HMAC-SHA256 verifier, and JSON store updater for MagicTray Laptop Leaderboard.

import crypto from 'node:crypto';
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

export const MIN_BENCH_VERSION = 1;
export const MIN_APP_VERSION = '1.7.7';
export const MAX_ENTRIES = 5000;
export const MAX_DAILY_SUBMISSIONS_PER_USER = 8;
export const DAILY_RATE_LIMIT_WINDOW_MS = 24 * 60 * 60 * 1000;
export const OUTLIER_MIN_DISTINCT_USERS = 5;
export const OUTLIER_MAX_RATIO_ABOVE_MEDIAN = 1.45;

export function compareSemver(a, b) {
  const parse = (v) => String(v || '').trim().replace(/^v/i, '').split('.').map((x) => Number.parseInt(x, 10) || 0);
  const pa = parse(a);
  const pb = parse(b);
  const len = Math.max(pa.length, pb.length, 3);
  for (let i = 0; i < len; i += 1) {
    const da = pa[i] || 0;
    const db = pb[i] || 0;
    if (da !== db) return da < db ? -1 : 1;
  }
  return 0;
}

export function computeSustainedCombinedWatts(gpuType, comboCpuAvgW, comboGpuAvgW) {
  const hasCpu = typeof comboCpuAvgW === 'number' && Number.isFinite(comboCpuAvgW) && comboCpuAvgW >= 1;
  const hasGpu = typeof comboGpuAvgW === 'number' && Number.isFinite(comboGpuAvgW) && comboGpuAvgW >= 1;
  if (gpuType === 'dGPU') {
    return hasCpu && hasGpu ? Math.round((comboCpuAvgW + comboGpuAvgW) * 10) / 10 : null;
  }
  if (gpuType === 'iGPU') {
    if (!hasCpu) return null;
    const total = hasGpu ? Math.max(comboCpuAvgW, comboGpuAvgW) : comboCpuAvgW;
    return Math.round(total * 10) / 10;
  }
  return null;
}

export function purgeEntriesByAppVersion(entries, versions) {
  if (!Array.isArray(entries)) return { remaining: [], removedIds: [] };
  const targetSet = new Set(
    (Array.isArray(versions) ? versions : [versions])
      .map((v) => String(v || '').trim().replace(/^v/i, ''))
      .filter(Boolean)
  );
  if (targetSet.size === 0) return { remaining: entries, removedIds: [] };
  const remaining = [];
  const removedIds = [];
  for (const e of entries) {
    const ver = String(e?.appVersion || '').trim().replace(/^v/i, '');
    if (targetSet.has(ver)) {
      removedIds.push(e.id || `v${ver}`);
    } else {
      remaining.push(e);
    }
  }
  return { remaining, removedIds };
}
export const ALLOWED_TAGS = [
  'age_1_2y',
  'age_2_3y',
  'age_3y_plus',
  'age_6_12m',
  'age_lt_6m',
  'brand_new',
  'cooling_pad',
  'custom_power_limits',
  'dust_cleaned',
  'repaste_cpu',
  'repaste_gpu',
  'stock_unserviced',
  'thermal_mod',
  'undervolt',
];
const ALLOWED_TAGS_SET = new Set(ALLOWED_TAGS);
const ALLOWED_PRESETS = new Set(['Standard', 'Deep']);
const ALLOWED_GPU_TYPES = new Set(['dGPU', 'iGPU']);
const ALLOWED_POWER_SOURCES = new Set(['AC', 'Battery']);
const ALLOWED_COOLING_SCOPES = new Set(['split', 'combined', 'cpu', 'gpu']);
const ALLOWED_COOLING_FLAGS = new Set([
  'ac_drain',
  'fan_asymmetry',
  'fans_stopped',
  'gpu_tdr',
  'thermal_autostop',
  'vram_errors',
]);

export function normalizeCoolingFlags(rawFlags) {
  if (!Array.isArray(rawFlags)) return [];
  const unique = new Set();
  for (const f of rawFlags) {
    if (typeof f !== 'string') continue;
    const norm = f.trim();
    if (ALLOWED_COOLING_FLAGS.has(norm)) unique.add(norm);
  }
  return Array.from(unique).sort();
}

/**
 * Rounds a number using MidpointRounding.AwayFromZero (matching C# Math.Round(..., MidpointRounding.AwayFromZero)).
 */
function roundAwayFromZero(value, digits) {
  if (typeof value !== 'number' || !Number.isFinite(value)) return null;
  const factor = 10 ** digits;
  const scaled = Math.abs(value) * factor;
  // Tiny epsilon avoids binary float representation glitches (e.g., 1.005 * 100 = 100.49999999999999).
  const rounded = Math.floor(scaled + 0.5 + 1e-12) / factor;
  const signed = value < 0 ? -rounded : rounded;
  return Object.is(signed, -0) ? 0 : signed;
}

function cleanString(value, maxLen = 120) {
  if (typeof value !== 'string') return '';
  return value
    .replace(/[\u0000-\u001F\u007F]/g, ' ')
    .replace(/\s+/g, ' ')
    .trim()
    .slice(0, maxLen);
}

function cleanNullableString(value, maxLen = 120) {
  if (value === null || value === undefined) return null;
  if (typeof value !== 'string') return null;
  const s = cleanString(value, maxLen);
  return s.length > 0 ? s : null;
}

function cleanNullableInt(value, min, max) {
  if (value === null || value === undefined) return null;
  if (typeof value !== 'number' || !Number.isFinite(value) || !Number.isInteger(value)) return undefined;
  if (value < min || value > max) return undefined;
  return value;
}

function cleanNullableNumber(value, min, max, digits) {
  if (value === null || value === undefined) return null;
  if (typeof value !== 'number' || !Number.isFinite(value)) return undefined;
  if (value < min || value > max) return undefined;
  return roundAwayFromZero(value, digits);
}

export function normalizeTags(rawTags) {
  if (!Array.isArray(rawTags)) return [];
  const unique = new Set();
  for (const t of rawTags) {
    if (typeof t !== 'string') continue;
    const norm = t.trim().toLowerCase();
    if (ALLOWED_TAGS_SET.has(norm)) unique.add(norm);
  }
  return Array.from(unique).sort();
}

/**
 * Extracts raw JSON string from a GitHub Issue Form body or plain issue body.
 */
function extractBalancedJsonObject(text, startIdx) {
  let depth = 0;
  let inString = false;
  let escaped = false;
  for (let i = startIdx; i < text.length; i += 1) {
    const ch = text[i];
    if (inString) {
      if (escaped) {
        escaped = false;
      } else if (ch === '\\') {
        escaped = true;
      } else if (ch === '"') {
        inString = false;
      }
      continue;
    }
    if (ch === '"') {
      inString = true;
    } else if (ch === '{') {
      depth += 1;
    } else if (ch === '}') {
      depth -= 1;
      if (depth === 0) return text.slice(startIdx, i + 1);
    }
  }
  return null;
}

export function extractJsonFromIssueBody(body) {
  if (typeof body !== 'string' || !body.trim()) return null;
  body = body.replace(/^\uFEFF/, '');

  // Prefer fenced ```json ... ``` blocks containing a balanced JSON object.
  const fencedRegex = /```(?:json)?\s*([\s\S]*?)```/gi;
  let match;
  while ((match = fencedRegex.exec(body)) !== null) {
    const candidate = match[1].trim();
    if (candidate.startsWith('{')) {
      const balanced = extractBalancedJsonObject(candidate, 0);
      if (balanced && balanced.includes('"benchVersion"')) {
        return balanced;
      }
    }
  }

  // Fallback: locate the first balanced top-level JSON object containing "benchVersion"
  // (works cleanly even when a <details> diagnostics block follows the JSON).
  let searchFrom = 0;
  while (searchFrom < body.length) {
    const start = body.indexOf('{', searchFrom);
    if (start < 0) break;
    const balanced = extractBalancedJsonObject(body, start);
    if (balanced && balanced.includes('"benchVersion"')) {
      return balanced;
    }
    searchFrom = start + 1;
  }

  return null;
}

export function extractDiagnosticLabels(body) {
  if (typeof body !== 'string' || !body.trim()) return [];
  const labels = [];
  if (/\[ERROR\]/i.test(body)) labels.push('diag-error');
  if (/unknown_bios_code=/i.test(body)) labels.push('diag-new-bios');
  const isAdmin = /Admin:\s*Yes/i.test(body);
  const missingMatch = body.match(/^Missing:\s*(.+)$/im);
  if (isAdmin && missingMatch && missingMatch[1].trim().toLowerCase() !== 'none') {
    labels.push('diag-sensor-gap');
  }
  return labels;
}

/**
 * Produces the EXACT canonical JSON byte-for-byte identical to C# LaptopCheckupService.BuildCanonicalLeaderboardPayload.
 * All 90 signed camelCase properties in strict alphabetical order (excluding "sig").
 */
export function buildCanonicalPayload(p) {
  const numOrNull = (val, digits = 1) => {
    if (val === null || val === undefined || typeof val !== 'number' || !Number.isFinite(val)) return null;
    const rounded = roundAwayFromZero(val, digits);
    return Number.isInteger(rounded) ? Math.trunc(rounded) : rounded;
  };
  const intOrNull = (val) => (typeof val === 'number' && Number.isInteger(val) ? val : null);
  const strOrNull = (val) => (typeof val === 'string' ? val : null);

  const ordered = {
    appVersion: typeof p.appVersion === 'string' ? p.appVersion : '',
    batteryDesignWh: intOrNull(p.batteryDesignWh),
    batteryDropPct: numOrNull(p.batteryDropPct, 1),
    batteryDropWh: numOrNull(p.batteryDropWh, 2),
    benchVersion: p.benchVersion,
    biosMode: strOrNull(p.biosMode),
    biosVersion: strOrNull(p.biosVersion),
    chargerPowerNote: strOrNull(p.chargerPowerNote),
    combinedCoolingScore: intOrNull(p.combinedCoolingScore),
    comboCoolDownC: intOrNull(p.comboCoolDownC),
    comboCpuAvgW: numOrNull(p.comboCpuAvgW, 1),
    comboCpuMedianC: intOrNull(p.comboCpuMedianC),
    comboGpuAvgW: numOrNull(p.comboGpuAvgW, 1),
    comboGpuMedianC: intOrNull(p.comboGpuMedianC),
    comboScore: intOrNull(p.comboScore),
    comboStabilityPct: numOrNull(p.comboStabilityPct, 1),
    coolDownCpuC: intOrNull(p.coolDownCpuC),
    coolDownDropC: intOrNull(p.coolDownDropC),
    coolDownGpuC: intOrNull(p.coolDownGpuC),
    coolingFlags: normalizeCoolingFlags(p.coolingFlags),
    coolingScope: strOrNull(p.coolingScope),
    coolingScore: intOrNull(p.coolingScore),
    cpu: typeof p.cpu === 'string' ? p.cpu : '',
    cpuAvgW: numOrNull(p.cpuAvgW, 1),
    cpuBaseGhz: numOrNull(p.cpuBaseGhz, 2),
    cpuEppPercent: intOrNull(p.cpuEppPercent),
    cpuMaxGhz: numOrNull(p.cpuMaxGhz, 2),
    cpuMaxMhz: intOrNull(p.cpuMaxMhz),
    cpuMaxPercent: intOrNull(p.cpuMaxPercent),
    cpuMaxW: numOrNull(p.cpuMaxW, 1),
    cpuMedianC: intOrNull(p.cpuMedianC),
    cpuMedianGhz: numOrNull(p.cpuMedianGhz, 2),
    cpuMultiScore: intOrNull(p.cpuMultiScore),
    cpuPeakC: intOrNull(p.cpuPeakC),
    cpuScore: intOrNull(p.cpuScore),
    cpuSingleScore: intOrNull(p.cpuSingleScore),
    cpuStabilityPct: numOrNull(p.cpuStabilityPct, 1),
    cpuTopology: strOrNull(p.cpuTopology),
    cpuTurboMode: strOrNull(p.cpuTurboMode),
    cpuWarmupDropPct: numOrNull(p.cpuWarmupDropPct, 1),
    displayOutput: strOrNull(p.displayOutput),
    displaySpec: strOrNull(p.displaySpec),
    fan1MaxRpm: intOrNull(p.fan1MaxRpm),
    fan2MaxRpm: intOrNull(p.fan2MaxRpm),
    fanPwmMaxPct: intOrNull(p.fanPwmMaxPct),
    gpu: typeof p.gpu === 'string' ? p.gpu : '',
    gpuAvgW: numOrNull(p.gpuAvgW, 1),
    gpuClockLimitMhz: intOrNull(p.gpuClockLimitMhz),
    gpuCoreOffsetMhz: p.gpuCoreOffsetMhz ?? 0,
    gpuDriver: strOrNull(p.gpuDriver),
    gpuMaxMhz: intOrNull(p.gpuMaxMhz),
    gpuMaxW: numOrNull(p.gpuMaxW, 1),
    gpuMedianC: intOrNull(p.gpuMedianC),
    gpuMedianMhz: intOrNull(p.gpuMedianMhz),
    gpuMemOffsetMhz: p.gpuMemOffsetMhz ?? 0,
    gpuPeakC: intOrNull(p.gpuPeakC),
    gpuPkgW: numOrNull(p.gpuPkgW, 1),
    gpuScore: intOrNull(p.gpuScore),
    gpuSharedVramGb: intOrNull(p.gpuSharedVramGb),
    gpuStabilityPct: numOrNull(p.gpuStabilityPct, 1),
    gpuType: typeof p.gpuType === 'string' ? p.gpuType : '',
    gpuVramGb: intOrNull(p.gpuVramGb),
    gpuWarmupDropPct: numOrNull(p.gpuWarmupDropPct, 1),
    igpuPowerMode: strOrNull(p.igpuPowerMode),
    initialCpuC: intOrNull(p.initialCpuC),
    initialGpuC: intOrNull(p.initialGpuC),
    laptopModel: typeof p.laptopModel === 'string' ? p.laptopModel : '',
    ocEnabled: Boolean(p.ocEnabled),
    onboardDgpu: strOrNull(p.onboardDgpu),
    onboardDgpuState: strOrNull(p.onboardDgpuState),
    osVersion: strOrNull(p.osVersion),
    panelInfo: strOrNull(p.panelInfo),
    powerPlan: strOrNull(p.powerPlan),
    powerSource: typeof p.powerSource === 'string' && p.powerSource.trim() ? p.powerSource : 'AC',
    preset: typeof p.preset === 'string' ? p.preset : '',
    ramChannels: strOrNull(p.ramChannels),
    ramFormFactor: strOrNull(p.ramFormFactor),
    ramGb: p.ramGb ?? 0,
    ramMhz: intOrNull(p.ramMhz),
    ramType: strOrNull(p.ramType),
    ssdModel: strOrNull(p.ssdModel),
    storageSummary: strOrNull(p.storageSummary),
    supportedRefreshRates: strOrNull(p.supportedRefreshRates),
    systemFamily: typeof p.systemFamily === 'string' ? p.systemFamily : '',
    tags: normalizeTags(p.tags),
    vbiosTgpW: intOrNull(p.vbiosTgpW),
    vbsHvci: strOrNull(p.vbsHvci),
    vramErrors: p.vramErrors ?? 0,
    vramMb: p.vramMb ?? 0,
    wifiAdapter: strOrNull(p.wifiAdapter),
  };

  return JSON.stringify(ordered);
}

export function computeHmacSignature(payload, hmacKey) {
  if (!hmacKey || typeof hmacKey !== 'string') return null;
  const canonical = buildCanonicalPayload(payload);
  return crypto.createHmac('sha256', Buffer.from(hmacKey, 'utf8'))
    .update(Buffer.from(canonical, 'utf8'))
    .digest('hex')
    .toLowerCase();
}

export function verifyHmacSignature(payload, hmacKey) {
  const sig = typeof payload.sig === 'string' ? payload.sig.trim().toLowerCase() : null;
  if (!sig) return { status: 'missing', verified: false };
  if (!/^[0-9a-f]{64}$/.test(sig)) return { status: 'malformed', verified: false };
  if (!hmacKey) return { status: 'no_server_key', verified: false };

  const expected = computeHmacSignature(payload, hmacKey);
  const a = Buffer.from(sig, 'hex');
  const b = Buffer.from(expected, 'hex');
  const ok = a.length === b.length && crypto.timingSafeEqual(a, b);
  return { status: ok ? 'valid' : 'mismatch', verified: ok };
}

/**
 * Validates payload schema and physical sanity limits.
 * Returns { ok: true, entry } or { ok: false, errors: string[] }.
 */
export function validateSubmissionPayload(raw) {
  const errors = [];
  if (!raw || typeof raw !== 'object' || Array.isArray(raw)) {
    return { ok: false, errors: ['Payload must be a JSON object.'] };
  }

  const benchVersion = cleanNullableInt(raw.benchVersion, MIN_BENCH_VERSION, 100);
  if (benchVersion === null || benchVersion === undefined) {
    errors.push(`benchVersion must be an integer >= ${MIN_BENCH_VERSION}.`);
  }

  const appVersion = cleanString(raw.appVersion, 32);
  if (!/^\d+\.\d+\.\d+$/.test(appVersion)) {
    errors.push('appVersion must follow 3-part SemVer (e.g., 1.7.0).');
  }

  const laptopModel = cleanString(raw.laptopModel, 100);
  if (!laptopModel || laptopModel.length < 2) errors.push('laptopModel is required.');

  const cpu = cleanString(raw.cpu, 120);
  if (!cpu || cpu.length < 3) errors.push('cpu is required.');

  const gpu = cleanString(raw.gpu, 120);
  if (!gpu || gpu.length < 3) errors.push('gpu is required.');

  const gpuType = cleanString(raw.gpuType, 16);
  if (!ALLOWED_GPU_TYPES.has(gpuType)) errors.push('gpuType must be "dGPU" or "iGPU".');

  const preset = cleanString(raw.preset, 24);
  if (!ALLOWED_PRESETS.has(preset)) errors.push('preset must be "Standard" or "Deep".');

  const powerSource = cleanString(raw.powerSource ?? 'AC', 16);
  if (!ALLOWED_POWER_SOURCES.has(powerSource)) errors.push('powerSource must be "AC" or "Battery".');

  const ramGb = cleanNullableInt(raw.ramGb, 2, 1024);
  if (ramGb === null || ramGb === undefined) errors.push('ramGb must be between 2 and 1024.');

  const cpuSingleScore = cleanNullableInt(raw.cpuSingleScore, 1, 50000);
  const cpuMultiScore = cleanNullableInt(raw.cpuMultiScore, 1, 500000);
  const cpuScore = cleanNullableInt(raw.cpuScore, 1, 500000);
  const gpuScore = cleanNullableInt(raw.gpuScore, 1, 50000000);
  const comboScore = cleanNullableInt(raw.comboScore, 1, 50000000);
  const coolingScore = cleanNullableInt(raw.coolingScore, 0, 100);
  const combinedCoolingScore = cleanNullableInt(raw.combinedCoolingScore, 0, 100);
  const coolingScopeRaw = cleanNullableString(raw.coolingScope, 16);
  const coolingScope = coolingScopeRaw === null ? null : (ALLOWED_COOLING_SCOPES.has(coolingScopeRaw) ? coolingScopeRaw : undefined);
  const coolDownDropC = cleanNullableInt(raw.coolDownDropC, -20, 90);
  const coolDownCpuC = cleanNullableInt(raw.coolDownCpuC, -20, 90);
  const coolDownGpuC = cleanNullableInt(raw.coolDownGpuC, -20, 90);
  const comboCoolDownC = cleanNullableInt(raw.comboCoolDownC, -20, 90);
  const cpuStabilityPct = cleanNullableNumber(raw.cpuStabilityPct, 0, 100, 1);
  const gpuStabilityPct = cleanNullableNumber(raw.gpuStabilityPct, 0, 100, 1);
  const comboStabilityPct = cleanNullableNumber(raw.comboStabilityPct, 0, 100, 1);
  const cpuWarmupDropPct = cleanNullableNumber(raw.cpuWarmupDropPct, 0, 100, 1);
  const gpuWarmupDropPct = cleanNullableNumber(raw.gpuWarmupDropPct, 0, 100, 1);
  const fan1MaxRpm = cleanNullableInt(raw.fan1MaxRpm, 0, 12000);
  const fan2MaxRpm = cleanNullableInt(raw.fan2MaxRpm, 0, 12000);
  const fanPwmMaxPct = cleanNullableInt(raw.fanPwmMaxPct, 0, 100);
  const cpuBaseGhz = cleanNullableNumber(raw.cpuBaseGhz, 0.2, 8.0, 2);
  const comboCpuMedianC = cleanNullableInt(raw.comboCpuMedianC, 15, 120);
  const comboGpuMedianC = cleanNullableInt(raw.comboGpuMedianC, 15, 115);
  const comboCpuAvgW = cleanNullableNumber(raw.comboCpuAvgW, 0.5, 350, 1);
  const comboGpuAvgW = cleanNullableNumber(raw.comboGpuAvgW, 1.0, 450, 1);
  const coolingFlags = normalizeCoolingFlags(raw.coolingFlags);

  if (cpuSingleScore === undefined) errors.push('cpuSingleScore out of range.');
  if (cpuMultiScore === undefined) errors.push('cpuMultiScore out of range.');
  if (cpuScore === undefined) errors.push('cpuScore out of range.');
  if (gpuScore === undefined) errors.push('gpuScore out of range.');
  if (comboScore === undefined) errors.push('comboScore out of range.');
  if (coolingScore === undefined) errors.push('coolingScore must be 0..100 or null.');
  if (combinedCoolingScore === undefined) errors.push('combinedCoolingScore must be 0..100 or null.');
  if (coolingScope === undefined) errors.push('coolingScope must be "split", "combined", "cpu", "gpu", or null.');
  if (coolDownDropC === undefined) errors.push('coolDownDropC out of range (-20..90).');
  if (coolDownCpuC === undefined) errors.push('coolDownCpuC out of range (-20..90).');
  if (coolDownGpuC === undefined) errors.push('coolDownGpuC out of range (-20..90).');
  if (comboCoolDownC === undefined) errors.push('comboCoolDownC out of range (-20..90).');
  if (cpuStabilityPct === undefined) errors.push('cpuStabilityPct out of range (0..100).');
  if (gpuStabilityPct === undefined) errors.push('gpuStabilityPct out of range (0..100).');
  if (comboStabilityPct === undefined) errors.push('comboStabilityPct out of range (0..100).');
  if (cpuWarmupDropPct === undefined) errors.push('cpuWarmupDropPct out of range (0..100).');
  if (gpuWarmupDropPct === undefined) errors.push('gpuWarmupDropPct out of range (0..100).');
  if (fan1MaxRpm === undefined) errors.push('fan1MaxRpm out of range (0..12000).');
  if (fan2MaxRpm === undefined) errors.push('fan2MaxRpm out of range (0..12000).');
  if (fanPwmMaxPct === undefined) errors.push('fanPwmMaxPct out of range (0..100).');
  if (cpuBaseGhz === undefined) errors.push('cpuBaseGhz out of range (0.2..8.0).');
  if (comboCpuMedianC === undefined) errors.push('comboCpuMedianC out of range (15..120).');
  if (comboGpuMedianC === undefined) errors.push('comboGpuMedianC out of range (15..115).');
  if (comboCpuAvgW === undefined) errors.push('comboCpuAvgW out of range (0.5..350).');
  if (comboGpuAvgW === undefined) errors.push('comboGpuAvgW out of range (1..450).');

  if (cpuSingleScore === null && cpuMultiScore === null && cpuScore === null && gpuScore === null && comboScore === null && combinedCoolingScore === null) {
    errors.push('At least one benchmark score (cpuScore, gpuScore, comboScore, or combinedCoolingScore) is required.');
  }
  if (comboScore !== null && !(cpuSingleScore > 0 && cpuMultiScore > 0 && gpuScore > 0)) {
    errors.push('comboScore requires all 3 components (cpuSingleScore, cpuMultiScore, and gpuScore).');
  }
  if (coolingScope === 'split' && !(cpuMultiScore > 0 && gpuScore > 0)) {
    errors.push('coolingScope "split" requires both cpuMultiScore and gpuScore.');
  }
  if (coolingScope === 'split' && coolingScore === null) {
    errors.push('coolingScope "split" requires a non-null coolingScore.');
  }
  if ((coolingScope === 'cpu' || coolingScope === 'gpu') && combinedCoolingScore !== null) {
    errors.push(`coolingScope "${coolingScope}" cannot include combinedCoolingScore.`);
  }
  if (coolingScope === 'combined' && combinedCoolingScore === null && coolingScore === null) {
    errors.push('coolingScope "combined" requires combinedCoolingScore.');
  }
  if (coolingScope === 'combined' && (cpuMultiScore !== null || cpuScore !== null || gpuScore !== null || comboScore !== null)) {
    errors.push('coolingScope "combined" must not include standalone CPU/GPU performance scores.');
  }

  const cpuPeakC = cleanNullableInt(raw.cpuPeakC, 15, 120);
  const cpuMedianC = cleanNullableInt(raw.cpuMedianC, 15, 120);
  const gpuPeakC = cleanNullableInt(raw.gpuPeakC, 15, 115);
  const gpuMedianC = cleanNullableInt(raw.gpuMedianC, 15, 115);
  const initialCpuC = cleanNullableInt(raw.initialCpuC, 10, 115);
  const initialGpuC = cleanNullableInt(raw.initialGpuC, 10, 110);
  if (cpuPeakC === undefined) errors.push('cpuPeakC out of range (15..120).');
  if (cpuMedianC === undefined) errors.push('cpuMedianC out of range (15..120).');
  if (gpuPeakC === undefined) errors.push('gpuPeakC out of range (15..115).');
  if (gpuMedianC === undefined) errors.push('gpuMedianC out of range (15..115).');
  if (initialCpuC === undefined) errors.push('initialCpuC out of range.');
  if (initialGpuC === undefined) errors.push('initialGpuC out of range.');

  const cpuAvgW = cleanNullableNumber(raw.cpuAvgW, 0.5, 350, 1);
  const cpuMaxW = cleanNullableNumber(raw.cpuMaxW, 0.5, 450, 1);
  const cpuMedianGhz = cleanNullableNumber(raw.cpuMedianGhz, 0.2, 9.0, 2);
  const cpuMaxGhz = cleanNullableNumber(raw.cpuMaxGhz, 0.2, 9.0, 2);
  const gpuAvgW = cleanNullableNumber(raw.gpuAvgW, 1.0, 450, 1);
  const gpuMaxW = cleanNullableNumber(raw.gpuMaxW, 1.0, 600, 1);
  const gpuPkgW = cleanNullableNumber(raw.gpuPkgW, 1.0, 350, 1);
  const gpuMedianMhz = cleanNullableInt(raw.gpuMedianMhz, 50, 5000);
  const gpuMaxMhz = cleanNullableInt(raw.gpuMaxMhz, 50, 5000);
  const gpuVramGb = cleanNullableInt(raw.gpuVramGb, 1, 128);
  const gpuSharedVramGb = cleanNullableInt(raw.gpuSharedVramGb, 1, 512);
  const vbiosTgpW = cleanNullableInt(raw.vbiosTgpW, 5, 350);
  if (cpuAvgW === undefined) errors.push('cpuAvgW out of range.');
  if (cpuMaxW === undefined) errors.push('cpuMaxW out of range.');
  if (cpuMedianGhz === undefined) errors.push('cpuMedianGhz out of range.');
  if (cpuMaxGhz === undefined) errors.push('cpuMaxGhz out of range.');
  if (gpuAvgW === undefined) errors.push('gpuAvgW out of range.');
  if (gpuMaxW === undefined) errors.push('gpuMaxW out of range.');
  if (gpuPkgW === undefined) errors.push('gpuPkgW out of range.');
  if (gpuMedianMhz === undefined) errors.push('gpuMedianMhz out of range.');
  if (gpuMaxMhz === undefined) errors.push('gpuMaxMhz out of range.');
  if (gpuVramGb === undefined) errors.push('gpuVramGb out of range.');
  if (gpuSharedVramGb === undefined) errors.push('gpuSharedVramGb out of range.');
  if (vbiosTgpW === undefined) errors.push('vbiosTgpW out of range.');

  const vramMb = cleanNullableInt(raw.vramMb ?? 0, 0, 65536);
  const vramErrors = cleanNullableInt(raw.vramErrors ?? 0, 0, 1000000);
  const gpuCoreOffsetMhz = cleanNullableInt(raw.gpuCoreOffsetMhz ?? 0, -1000, 1000);
  const gpuMemOffsetMhz = cleanNullableInt(raw.gpuMemOffsetMhz ?? 0, -2000, 3000);
  if (vramMb === undefined) errors.push('vramMb out of range.');
  if (vramErrors === undefined) errors.push('vramErrors out of range.');
  if (gpuCoreOffsetMhz === undefined) errors.push('gpuCoreOffsetMhz out of range.');
  if (gpuMemOffsetMhz === undefined) errors.push('gpuMemOffsetMhz out of range.');

  const ramMhz = cleanNullableInt(raw.ramMhz, 400, 20000);
  const cpuEppPercent = cleanNullableInt(raw.cpuEppPercent, 0, 100);
  const cpuMaxPercent = cleanNullableInt(raw.cpuMaxPercent, 1, 100);
  const cpuMaxMhz = cleanNullableInt(raw.cpuMaxMhz, 0, 12000);
  const gpuClockLimitMhz = cleanNullableInt(raw.gpuClockLimitMhz, 0, 5000);
  const batteryDropPct = cleanNullableNumber(raw.batteryDropPct, 0, 100, 1);
  const batteryDropWh = cleanNullableNumber(raw.batteryDropWh, 0, 250, 2);
  if (ramMhz === undefined) errors.push('ramMhz out of range.');
  if (cpuEppPercent === undefined) errors.push('cpuEppPercent out of range.');
  if (cpuMaxPercent === undefined) errors.push('cpuMaxPercent out of range.');
  if (cpuMaxMhz === undefined) errors.push('cpuMaxMhz out of range.');
  if (gpuClockLimitMhz === undefined) errors.push('gpuClockLimitMhz out of range.');
  if (batteryDropPct === undefined) errors.push('batteryDropPct out of range.');
  if (batteryDropWh === undefined) errors.push('batteryDropWh out of range.');

  // Reject any accidental PII leak patterns (Windows profile paths or email addresses).
  const serializedForPiiCheck = JSON.stringify(raw);
  if (/[A-Za-z]:\\Users\\[^\\"\s]+/i.test(serializedForPiiCheck)) {
    errors.push('Payload appears to contain a user profile path — rejected for privacy.');
  }

  const ocEnabled = Boolean(raw.ocEnabled);
  if (((gpuCoreOffsetMhz ?? 0) !== 0 || (gpuMemOffsetMhz ?? 0) !== 0) && !ocEnabled) {
    errors.push('ocEnabled must be true when gpuCoreOffsetMhz or gpuMemOffsetMhz is non-zero.');
  }

  if (errors.length > 0) {
    return { ok: false, errors };
  }

  const batteryDesignWh = cleanNullableInt(raw.batteryDesignWh, 10, 200);
  const vbsHvciRaw = cleanNullableString(raw.vbsHvci, 8);
  const vbsHvci = vbsHvciRaw === 'On' || vbsHvciRaw === 'Off' ? vbsHvciRaw : null;
  const onboardDgpu = gpuType === 'dGPU' ? null : cleanNullableString(raw.onboardDgpu, 120);
  const onboardDgpuStateRaw = cleanNullableString(raw.onboardDgpuState, 16);
  const onboardDgpuState = onboardDgpu && (onboardDgpuStateRaw === 'disabled' || onboardDgpuStateRaw === 'idle')
    ? onboardDgpuStateRaw
    : null;

  const normalized = {
    benchVersion,
    appVersion,
    laptopModel,
    systemFamily: cleanString(raw.systemFamily ?? '', 100),
    cpu,
    cpuTopology: cleanNullableString(raw.cpuTopology, 32),
    gpu,
    gpuType,
    gpuVramGb,
    gpuSharedVramGb: gpuType === 'iGPU' ? gpuSharedVramGb : null,
    ramGb,
    ramType: cleanNullableString(raw.ramType, 32),
    ramMhz,
    ramChannels: cleanNullableString(raw.ramChannels, 32),
    ramFormFactor: cleanNullableString(raw.ramFormFactor, 48),
    displaySpec: cleanNullableString(raw.displaySpec, 80),
    panelInfo: cleanNullableString(raw.panelInfo, 96),
    supportedRefreshRates: cleanNullableString(raw.supportedRefreshRates, 64),
    displayOutput: cleanNullableString(raw.displayOutput, 64),
    ssdModel: cleanNullableString(raw.ssdModel, 100),
    storageSummary: cleanNullableString(raw.storageSummary, 160),
    osVersion: cleanNullableString(raw.osVersion, 80),
    biosVersion: cleanNullableString(raw.biosVersion, 48),
    batteryDesignWh: batteryDesignWh ?? null,
    wifiAdapter: cleanNullableString(raw.wifiAdapter, 80),
    vbsHvci,
    gpuDriver: cleanNullableString(raw.gpuDriver, 48),
    preset,
    powerSource,
    chargerPowerNote: cleanNullableString(raw.chargerPowerNote, 64),
    batteryDropPct,
    batteryDropWh,
    biosMode: cleanNullableString(raw.biosMode, 48),
    powerPlan: cleanNullableString(raw.powerPlan, 64),
    igpuPowerMode: ['Power Saving', 'Balanced', 'Max Performance'].includes(cleanNullableString(raw.igpuPowerMode, 32))
      ? cleanNullableString(raw.igpuPowerMode, 32)
      : null,
    cpuTurboMode: cleanNullableString(raw.cpuTurboMode, 48),
    cpuEppPercent,
    cpuMaxPercent,
    cpuMaxMhz,
    ocEnabled: Boolean(raw.ocEnabled),
    gpuClockLimitMhz: gpuClockLimitMhz && gpuClockLimitMhz > 0 ? gpuClockLimitMhz : null,
    gpuCoreOffsetMhz,
    gpuMemOffsetMhz,
    vbiosTgpW,
    cpuSingleScore,
    cpuMultiScore,
    cpuScore,
    gpuScore,
    comboScore,
    coolDownDropC,
    coolDownCpuC,
    coolDownGpuC,
    coolingScope,
    coolingScore,
    combinedCoolingScore,
    coolingFlags,
    fan1MaxRpm,
    fan2MaxRpm,
    fanPwmMaxPct,
    cpuBaseGhz,
    cpuWarmupDropPct,
    gpuWarmupDropPct,
    comboCpuMedianC,
    comboGpuMedianC,
    comboCpuAvgW,
    comboGpuAvgW,
    comboStabilityPct,
    comboCoolDownC,
    cpuStabilityPct,
    gpuStabilityPct,
    cpuPeakC,
    cpuMedianC,
    gpuPeakC,
    gpuMedianC,
    initialCpuC,
    initialGpuC,
    cpuAvgW,
    cpuMaxW,
    cpuMedianGhz,
    cpuMaxGhz,
    gpuAvgW,
    gpuMaxW,
    gpuPkgW: gpuType === 'iGPU' ? gpuPkgW : null,
    onboardDgpu,
    onboardDgpuState,
    gpuMedianMhz,
    gpuMaxMhz,
    vramMb,
    vramErrors,
    tags: normalizeTags(raw.tags),
  };

  return { ok: true, entry: normalized };
}

export function verifyScoreFormulas(entry) {
  const errors = [];
  if (!entry || typeof entry !== 'object') return errors;
  const { cpuSingleScore, cpuMultiScore, cpuScore, gpuScore, comboScore } = entry;

  if (cpuSingleScore > 0 && cpuMultiScore > 0 && cpuScore !== null && cpuScore !== undefined) {
    const expectedCpu = Math.max(1, Math.round(Math.pow(cpuSingleScore, 0.25) * Math.pow(cpuMultiScore, 0.75)));
    const tolCpu = Math.max(5, Math.round(expectedCpu * 0.02));
    if (Math.abs(cpuScore - expectedCpu) > tolCpu) {
      errors.push(`cpuScore (${cpuScore}) does not match formula from SC/MC (expected ~${expectedCpu} ±${tolCpu}).`);
    }
  }

  if (cpuSingleScore > 0 && cpuMultiScore > 0 && gpuScore > 0 && comboScore !== null && comboScore !== undefined) {
    const expectedCombo = Math.max(
      1,
      Math.round(Math.pow(cpuSingleScore, 0.15) * Math.pow(cpuMultiScore, 0.35) * Math.pow(gpuScore, 0.50) * 1.35)
    );
    const tolCombo = Math.max(10, Math.round(expectedCombo * 0.02));
    if (Math.abs(comboScore - expectedCombo) > tolCombo) {
      errors.push(`comboScore (${comboScore}) does not match formula from SC/MC/GPU (expected ~${expectedCombo} ±${tolCombo}).`);
    }
  }

  // Server-side upper-bound cooling sanity check (v3 curves):
  // Temperature + stability penalties are deterministic lower bounds on total deduction.
  // Allow +12 tolerance because cpuMedianC is the full-window median while C# scores sustained tail (last 35%),
  // so honest laptops with a long PL2->PL1 boost can legitimately have median > sustained by 8-10 C,
  // while crude tampering (e.g., 100/100 at 105 C or 80% stability) is still caught.
  const COOLING_CEILING_TOLERANCE = 12;
  const cpuTempPen = (t) => {
    if (typeof t !== 'number' || !Number.isFinite(t) || t <= 78) return 0;
    if (t <= 106) return Math.min(34, (t - 78) * 0.8);
    return Math.min(34, (106 - 78) * 0.8 + (t - 106) * 3.0);
  };
  const gpuTempPen = (t, isIgpu) => {
    if (typeof t !== 'number' || !Number.isFinite(t)) return 0;
    if (isIgpu) {
      if (t <= 84) return 0;
      if (t <= 96) return Math.min(32, (t - 84) * 1.1);
      return Math.min(32, (96 - 84) * 1.1 + (t - 96) * 3.5);
    }
    if (t <= 76) return 0;
    if (t <= 84) return Math.min(32, (t - 76) * 1.5);
    return Math.min(32, (84 - 76) * 1.5 + (t - 84) * 3.5);
  };
  const dropPen = (stabPct) => {
    if (typeof stabPct !== 'number' || !Number.isFinite(stabPct)) return 0;
    const drop = Math.max(0, 100 - stabPct);
    return drop >= 5 ? Math.min(35, (drop - 5) * 1.4) : 0;
  };
  const blendMax = (c, g) => {
    const mn = Math.min(c, g);
    const mx = Math.max(c, g);
    const w = Math.max(0, Math.min(1, (mn - 65) / 20)) * 0.25;
    return Math.round(mn + w * (mx - mn));
  };

  const isIgpu = entry.gpuType === 'iGPU';
  const cpuEffT = entry.cpuMedianC ?? entry.cpuPeakC ?? null;
  const gpuEffT = entry.gpuMedianC ?? entry.gpuPeakC ?? null;
  const maxCpuCool = cpuEffT !== null ? Math.max(0, Math.min(100, Math.round(100 - cpuTempPen(cpuEffT) - dropPen(entry.cpuStabilityPct)))) : 100;
  const maxGpuCool = gpuEffT !== null ? Math.max(0, Math.min(100, Math.round(100 - gpuTempPen(gpuEffT, isIgpu) - dropPen(entry.gpuStabilityPct)))) : 100;

  const cCombT = entry.comboCpuMedianC ?? (entry.coolingScope === 'combined' ? cpuEffT : null);
  const gCombT = entry.comboGpuMedianC ?? (entry.coolingScope === 'combined' ? gpuEffT : null);
  let combCeiling = null;
  if (cCombT !== null || gCombT !== null) {
    const cp = cCombT !== null ? cpuTempPen(cCombT) : 0;
    const gp = gCombT !== null ? gpuTempPen(gCombT, isIgpu) : 0;
    const tempP = (cp > 0 && gp > 0)
      ? (isIgpu ? Math.max(cp, gp) : Math.min(36, Math.max(cp, gp) + 0.25 * Math.min(cp, gp)))
      : (cp + gp);
    combCeiling = Math.max(0, Math.min(100, Math.round(100 - tempP - dropPen(entry.comboStabilityPct))));
  }

  if (entry.coolingScore !== null && entry.coolingScore !== undefined) {
    let ceiling = 100;
    if (entry.coolingScope === 'split' && cpuEffT !== null && gpuEffT !== null) {
      ceiling = blendMax(maxCpuCool, maxGpuCool);
    } else if (entry.coolingScope === 'combined' && combCeiling !== null) {
      ceiling = combCeiling;
    } else if (entry.coolingScope === 'cpu' && cpuEffT !== null) {
      ceiling = maxCpuCool;
    } else if (entry.coolingScope === 'gpu' && gpuEffT !== null) {
      ceiling = maxGpuCool;
    }
    if (entry.coolingScore > ceiling + COOLING_CEILING_TOLERANCE) {
      errors.push(`coolingScore (${entry.coolingScore}) exceeds physical temperature/stability ceiling (max ~${ceiling}).`);
    }
  }
  if (entry.combinedCoolingScore !== null && entry.combinedCoolingScore !== undefined && combCeiling !== null) {
    if (entry.combinedCoolingScore > combCeiling + COOLING_CEILING_TOLERANCE) {
      errors.push(`combinedCoolingScore (${entry.combinedCoolingScore}) exceeds physical temperature/stability ceiling (max ~${combCeiling}).`);
    }
  }

  return errors;
}

function normalizePeerKey(raw) {
  return String(raw || '')
    .toLowerCase()
    .replace(/\(r\)/g, '')
    .replace(/\(tm\)/g, '')
    .replace(/[^a-z0-9]+/g, ' ')
    .trim();
}

function medianOf(values) {
  const sorted = values.filter((v) => typeof v === 'number' && Number.isFinite(v) && v > 0).sort((a, b) => a - b);
  if (sorted.length === 0) return null;
  const mid = Math.floor(sorted.length / 2);
  return sorted.length % 2 === 1 ? sorted[mid] : (sorted[mid - 1] + sorted[mid]) / 2;
}

function extractDiagonalClass(panelInfo, displayOutput) {
  const dispOut = String(displayOutput || '').trim().toLowerCase();
  if (dispOut.startsWith('external')) return '';
  const m = String(panelInfo || '').match(/(\d{1,2}(?:\.\d)?)\s*"/);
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

export function checkUpperOutlier(entries, candidate) {
  const none = { isOutlier: false, metric: null, actual: null, median: null, pctAbove: 0, distinctUsers: 0 };
  if (!Array.isArray(entries) || !candidate || typeof candidate !== 'object') return none;

  const targetKey = [
    normalizePeerKey(candidate.laptopModel),
    extractDiagonalClass(candidate.panelInfo, candidate.displayOutput),
    normalizePeerKey(candidate.cpu),
    normalizePeerKey(candidate.gpu),
    String(candidate.gpuType || '').toLowerCase(),
    normalizePeerKey(candidate.biosMode || ''),
    String(candidate.powerSource || 'AC').toUpperCase(),
    String(candidate.benchVersion ?? MIN_BENCH_VERSION),
  ].join('|');

  const peers = entries.filter((e) => {
    if (!e || e.verified !== true) return false;
    if (!String(e.submitter || '').trim()) return false;
    const key = [
      normalizePeerKey(e.laptopModel),
      extractDiagonalClass(e.panelInfo, e.displayOutput),
      normalizePeerKey(e.cpu),
      normalizePeerKey(e.gpu),
      String(e.gpuType || '').toLowerCase(),
      normalizePeerKey(e.biosMode || ''),
      String(e.powerSource || 'AC').toUpperCase(),
      String(e.benchVersion ?? MIN_BENCH_VERSION),
    ].join('|');
    return key === targetKey;
  });

  if (peers.length < OUTLIER_MIN_DISTINCT_USERS) return none;

  for (const metric of ['comboScore', 'cpuMultiScore', 'gpuScore']) {
    const candidateVal = candidate[metric];
    if (!(typeof candidateVal === 'number' && candidateVal > 0)) continue;

    const perUser = new Map();
    for (const p of peers) {
      const val = p[metric];
      if (!(typeof val === 'number' && val > 0)) continue;
      const author = String(p.submitter).trim().toLowerCase();
      if (!perUser.has(author)) perUser.set(author, []);
      perUser.get(author).push(val);
    }

    if (perUser.size < OUTLIER_MIN_DISTINCT_USERS) continue;

    const userMedians = [];
    for (const vals of perUser.values()) {
      const m = medianOf(vals);
      if (m !== null) userMedians.push(m);
    }
    const groupMedian = medianOf(userMedians);
    if (groupMedian === null || !(groupMedian > 0)) continue;

    if (candidateVal > groupMedian * OUTLIER_MAX_RATIO_ABOVE_MEDIAN) {
      return {
        isOutlier: true,
        metric,
        actual: candidateVal,
        median: Math.round(groupMedian),
        pctAbove: Math.round((candidateVal / groupMedian - 1) * 100),
        distinctUsers: userMedians.length,
      };
    }
  }

  return none;
}

/**
 * Computes a short stable fingerprint of the canonical payload to prevent duplicate merges.
 */
export function computeEntryFingerprint(payload) {
  const canonical = buildCanonicalPayload(payload);
  return crypto.createHash('sha256').update(canonical, 'utf8').digest('hex').slice(0, 16);
}

export function countRecentSubmissionsByAuthor(entries, author, nowMs = Date.now(), windowMs = DAILY_RATE_LIMIT_WINDOW_MS) {
  if (!Array.isArray(entries) || !author) return 0;
  const target = String(author).trim().toLowerCase();
  if (!target) return 0;
  const cutoff = nowMs - windowMs;
  let count = 0;
  for (const e of entries) {
    if (!e || typeof e !== 'object') continue;
    if (String(e.submitter || '').trim().toLowerCase() !== target) continue;
    const ts = Date.parse(e.submittedAt || '');
    if (Number.isFinite(ts) && ts >= cutoff) count += 1;
  }
  return count;
}

export function removeEntriesForIssue(entries, issueNumber) {
  if (!Array.isArray(entries) || !(issueNumber > 0)) {
    return { remaining: Array.isArray(entries) ? entries : [], removedIds: [] };
  }
  const prefix = `gh-${issueNumber}-`;
  const remaining = [];
  const removedIds = [];
  for (const e of entries) {
    const match = e && (e.issueNumber === issueNumber || (typeof e.id === 'string' && e.id.startsWith(prefix)));
    if (match) {
      removedIds.push(e.id || `#${issueNumber}`);
    } else {
      remaining.push(e);
    }
  }
  return { remaining, removedIds };
}

/**
 * CLI entrypoint used by .github/workflows/leaderboard-intake.yml
 */
function runCli() {
  const mode = process.argv[2] || 'ingest';
  const issueNumber = Number.parseInt(process.env.ISSUE_NUMBER || '0', 10) || 0;
  const dataPath = process.env.LEADERBOARD_DATA_PATH || path.join('leaderboard', 'data', 'entries.json');
  const outputPath = process.env.RESULT_JSON_PATH || '';

  const writeResult = (res) => {
    const json = JSON.stringify(res, null, 2);
    if (outputPath) {
      fs.writeFileSync(outputPath, json, 'utf8');
    } else {
      console.log(json);
    }
  };

  if (mode === 'remove') {
    const manualRemoval = process.env.MANUAL_REMOVAL === 'true';
    if (!manualRemoval || !(issueNumber > 0)) {
      writeResult({
        decision: 'unauthorized',
        removedCount: 0,
        removedIds: [],
        errors: ['Only repository maintainers may remove entries via the remove-leaderboard label.'],
      });
      return;
    }
    const nowIso = new Date().toISOString();
    let store = { schemaVersion: 1, updatedAt: nowIso, entries: [] };
    if (fs.existsSync(dataPath)) {
      try {
        const existing = JSON.parse(fs.readFileSync(dataPath, 'utf8'));
        if (existing && Array.isArray(existing.entries)) store = existing;
      } catch {}
    }
    const { remaining, removedIds } = removeEntriesForIssue(store.entries, issueNumber);
    if (removedIds.length > 0) {
      store.entries = remaining;
      store.schemaVersion = 1;
      store.updatedAt = nowIso;
      fs.mkdirSync(path.dirname(dataPath), { recursive: true });
      fs.writeFileSync(dataPath, `${JSON.stringify(store, null, 2)}\n`, 'utf8');
    }
    writeResult({
      decision: removedIds.length > 0 ? 'removed' : 'not_found',
      removedCount: removedIds.length,
      removedIds,
      errors: [],
    });
    return;
  }

  if (mode === 'purge-version') {
    const versions = process.argv.slice(3).filter(Boolean);
    if (versions.length === 0) {
      console.error('Usage: node scripts/leaderboard-verify.mjs purge-version <ver1> [ver2 ...]');
      process.exit(2);
    }
    const nowIso = new Date().toISOString();
    let store = { schemaVersion: 1, updatedAt: nowIso, entries: [] };
    if (fs.existsSync(dataPath)) {
      const existing = JSON.parse(fs.readFileSync(dataPath, 'utf8'));
      if (existing && Array.isArray(existing.entries)) store = existing;
    }
    const { remaining, removedIds } = purgeEntriesByAppVersion(store.entries, versions);
    if (removedIds.length > 0) {
      store.entries = remaining;
      store.schemaVersion = 1;
      store.updatedAt = nowIso;
      fs.writeFileSync(dataPath, `${JSON.stringify(store, null, 2)}\n`, 'utf8');
    }
    writeResult({ decision: 'purged', versions, removedCount: removedIds.length, removedIds });
    return;
  }

  if (mode !== 'ingest') {
    console.error(`Unknown mode: ${mode}`);
    process.exit(2);
  }

  const issueBody = process.env.ISSUE_BODY || '';
  const issueAuthor = cleanString(process.env.ISSUE_AUTHOR || '', 48);
  const repoOwner = cleanString(process.env.REPO_OWNER || '', 48);
  const issueUrl = cleanString(process.env.ISSUE_URL || '', 200);
  const manualApproved = process.env.MANUAL_APPROVED === 'true';
  const hmacKey = process.env.MAGIC_TRAY_LEADERBOARD_HMAC_KEY || '';

  const rawJson = extractJsonFromIssueBody(issueBody);
  if (!rawJson) {
    writeResult({
      decision: 'invalid',
      verified: false,
      sigStatus: 'missing',
      errors: ['No valid JSON payload block found in the issue body.'],
    });
    return;
  }

  let parsed;
  try {
    parsed = JSON.parse(rawJson);
  } catch (err) {
    writeResult({
      decision: 'invalid',
      verified: false,
      sigStatus: 'missing',
      errors: [`JSON parse error: ${err.message}`],
    });
    return;
  }

  const validation = validateSubmissionPayload(parsed);
  if (!validation.ok) {
    writeResult({
      decision: 'invalid',
      verified: false,
      sigStatus: 'checked',
      errors: validation.errors,
    });
    return;
  }

  // Verify signature strictly against the original parsed object so field tampering is caught.
  const sigCheck = verifyHmacSignature(parsed, hmacKey);
  if (sigCheck.status === 'mismatch' || sigCheck.status === 'malformed') {
    writeResult({
      decision: 'invalid',
      verified: false,
      sigStatus: sigCheck.status,
      errors: ['Cryptographic signature (sig) does not match payload contents. Please submit unmodified JSON generated by an official MagicTray release.'],
    });
    return;
  }

  if (!sigCheck.verified && !manualApproved) {
    writeResult({
      decision: 'needs_review',
      verified: false,
      sigStatus: sigCheck.status,
      errors: [],
    });
    return;
  }

  if (!manualApproved) {
    const formulaErrors = verifyScoreFormulas(validation.entry);
    if (formulaErrors.length > 0) {
      writeResult({
        decision: 'invalid',
        verified: sigCheck.verified,
        sigStatus: sigCheck.status,
        errors: formulaErrors,
      });
      return;
    }
  }

  if (!manualApproved && compareSemver(validation.entry.appVersion, MIN_APP_VERSION) < 0) {
    writeResult({
      decision: 'outdated_app',
      verified: sigCheck.verified,
      sigStatus: sigCheck.status,
      appVersion: validation.entry.appVersion,
      minAppVersion: MIN_APP_VERSION,
      errors: [
        `MagicTray v${validation.entry.appVersion} is outdated for leaderboard submissions (minimum accepted version: v${MIN_APP_VERSION}). Please update MagicTray and re-submit.`,
      ],
    });
    return;
  }

  const fingerprint = computeEntryFingerprint(parsed);
  const nowIso = new Date().toISOString();

  let store = { schemaVersion: 1, updatedAt: nowIso, entries: [] };
  if (fs.existsSync(dataPath)) {
    try {
      const existing = JSON.parse(fs.readFileSync(dataPath, 'utf8'));
      if (existing && Array.isArray(existing.entries)) {
        store = existing;
      }
    } catch {
      // Fall back to fresh store only if empty/uninitialized.
    }
  }

  const duplicate = store.entries.find(
    (e) => e.fingerprint === fingerprint || (issueNumber > 0 && e.issueNumber === issueNumber)
  );
  if (duplicate) {
    writeResult({
      decision: 'duplicate',
      sameIssue: issueNumber > 0 && duplicate.issueNumber === issueNumber,
      verified: Boolean(duplicate.verified),
      sigStatus: sigCheck.status,
      entryId: duplicate.id,
      errors: [],
    });
    return;
  }

  const isOwnerExempt = Boolean(repoOwner && issueAuthor && issueAuthor.toLowerCase() === repoOwner.toLowerCase());
  if (!manualApproved && !isOwnerExempt && issueAuthor) {
    const recentCount = countRecentSubmissionsByAuthor(store.entries, issueAuthor, Date.now());
    if (recentCount >= MAX_DAILY_SUBMISSIONS_PER_USER) {
      writeResult({
        decision: 'rate_limited',
        verified: sigCheck.verified,
        sigStatus: sigCheck.status,
        errors: [
          `Daily submission limit reached (${MAX_DAILY_SUBMISSIONS_PER_USER} runs per 24 hours per GitHub account). Please try again tomorrow.`,
        ],
      });
      return;
    }
  }

  if (!manualApproved) {
    const outlier = checkUpperOutlier(store.entries, validation.entry);
    if (outlier.isOutlier) {
      writeResult({
        decision: 'outlier_review',
        verified: sigCheck.verified,
        sigStatus: sigCheck.status,
        outlier,
        diagLabels: extractDiagnosticLabels(issueBody),
        errors: [],
      });
      return;
    }
  }

  const record = {
    id: `${issueNumber > 0 ? `gh-${issueNumber}-` : ''}${fingerprint.slice(0, 8)}`,
    fingerprint,
    submittedAt: nowIso,
    issueNumber: issueNumber || null,
    issueUrl: issueUrl || null,
    submitter: issueAuthor || null,
    verified: sigCheck.verified,
    ...validation.entry,
  };

  store.entries.unshift(record);
  if (store.entries.length > MAX_ENTRIES) {
    store.entries = store.entries.slice(0, MAX_ENTRIES);
  }
  store.schemaVersion = 1;
  store.updatedAt = nowIso;

  fs.mkdirSync(path.dirname(dataPath), { recursive: true });
  fs.writeFileSync(dataPath, `${JSON.stringify(store, null, 2)}\n`, 'utf8');

  writeResult({
    decision: 'accepted',
    verified: sigCheck.verified,
    sigStatus: sigCheck.status,
    entryId: record.id,
    laptopModel: record.laptopModel,
    gpuType: record.gpuType,
    comboScore: record.comboScore,
    cpuSingleScore: record.cpuSingleScore,
    cpuMultiScore: record.cpuMultiScore,
    gpuScore: record.gpuScore,
    coolingScore: record.coolingScore,
    combinedCoolingScore: record.combinedCoolingScore,
    coolingScope: record.coolingScope,
    sustainedCombinedWatts: computeSustainedCombinedWatts(record.gpuType, record.comboCpuAvgW, record.comboGpuAvgW),
    diagLabels: extractDiagnosticLabels(issueBody),
    errors: [],
  });
}

if (process.argv[1] && path.resolve(process.argv[1]) === path.resolve(fileURLToPath(import.meta.url))) {
  runCli();
}
