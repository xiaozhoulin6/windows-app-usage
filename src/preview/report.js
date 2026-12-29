"use strict";

const byId = id => document.getElementById(id);
const periods = [...document.querySelectorAll("[data-range]")];
const previousCaptions = ["前一天", "上周", "上个月", "前一段"];
const nextCaptions = ["后一天", "下周", "下个月", "后一段"];
const currentCaptions = ["今天", "本周", "本月", "到今天"];
const palette = ["#395ac4", "#496793", "#a25220", "#a44363", "#43735d", "#7352a2", "#18738a", "#855e2f", "#336bb1", "#675a7d", "#ac4844"];
const bridge = window.chrome?.webview;
const live = new URLSearchParams(window.location.search).get("live") === "1";
const hostVersion = new URLSearchParams(window.location.search).get("v");
const legacyHost = live && !["3", "4", "5", "6", "7", "8", "9", "10", "11"].includes(hostVersion);
const onDemand = live && hostVersion === "11";
let report;
let pending = false;
let focusDay = false;
let automatic = false;
let queued = null;
const pendingSteps = [];
let expanded = false;
let detail = false;
let timelineHour = null;
let jumpPending = false;
let sitesExpanded = false;
const dialog = byId("sites");
const siteSearch = byId("site-search");
const cutoffs = [600, 1800, 3600];
const cutoffLabels = ["10 分钟", "30 分钟", "1 小时"];
const mode = byId("group-mode");
const search = byId("app-search");
const more = byId("more-apps");
const timelineToggle = byId("timeline-toggle");

function element(tag, className, value) {
  const node = document.createElement(tag);
  if (className) node.className = className;
  if (value !== undefined) node.textContent = value;
  return node;
}

function appColor(id) {
  let hash = 2166136261;
  for (let index = 0; index < id.length; index++) {
    hash = Math.imul(hash ^ id.charCodeAt(index), 16777619);
  }
  return palette[(hash >>> 0) % palette.length];
}

function markerKey(data, id, row) {
  if (row?.icon && Object.hasOwn(data.icons || {}, row.icon)) return row.icon;
  return row?.parts?.find(part => part.key.startsWith("site:"))?.key || id;
}

function appMarker(data, id, row) {
  if (row?.kind === "unknown") {
    const globe = element("span", "app-marker globe unknown");
    globe.setAttribute("aria-hidden", "true");
    return globe;
  }
  id = markerKey(data, id, row);
  const marker = element("span", "app-marker");
  marker.setAttribute("aria-hidden", "true");
  if (row?.kind === "group") marker.classList.add("grouped");
  if (id.startsWith("site:")) {
    const host = id.slice(5).replace(/^www\./, "");
    marker.style.setProperty("--series", appColor(id));
    marker.append(element("span", "site-letter", host.charAt(0).toUpperCase()));
  } else {
    const label = row?.name || id.replace(/^app:/, "");
    marker.style.setProperty("--series", appColor(id));
    marker.append(element("span", "app-letter", Array.from(label.trim())[0]?.toUpperCase() || "·"));
  }
  const token = data.icons && Object.hasOwn(data.icons, id) ? data.icons[id] : null;
  if (token && /^[a-f0-9]{64}$/i.test(token)) {
    const image = element("img");
    image.alt = "";
    image.loading = "lazy";
    image.addEventListener("load", () => marker.classList.add("has-icon"), { once: true });
    image.src = "https://icons.app-usage.invalid/" + token;
    marker.append(image);
  }
  return marker;
}

function durationParts(seconds) {
  const whole = Math.round(seconds);
  const hours = Math.floor(whole / 3600);
  const minutes = Math.floor(whole % 3600 / 60);
  const rest = whole % 60;
  if (hours) return [[hours, "小时"], [minutes, "分"]];
  if (minutes) return [[minutes, "分"], [rest, "秒"]];
  return [[rest, "秒"]];
}

function duration(seconds, exact = false) {
  const parts = durationParts(seconds);
  if (exact && parts[0][1] === "小时") parts.push([Math.round(seconds) % 60, "秒"]);
  return parts.map(([value, unit]) => value + " " + unit).join(" ");
}

function percent(value, total) {
  return total > 0 ? Math.max(0, Math.min(100, value / total * 100)) + "%" : "0%";
}

const shareLabel = new Intl.NumberFormat("zh-CN", { style: "percent", maximumFractionDigits: 1 });

function compactDuration(seconds) {
  return durationParts(seconds).filter(([value]) => value > 0)
    .map(([value, unit]) => value + (unit === "小时" ? "时" : unit)).join("");
}

function calendarDates(start, end) {
  const cursor = new Date(start + "T00:00:00Z");
  const result = Array((cursor.getUTCDay() + 6) % 7).fill(null);
  const last = new Date(end + "T00:00:00Z");
  for (; cursor <= last; cursor.setUTCDate(cursor.getUTCDate() + 1)) {
    result.push(cursor.toISOString().slice(0, 10));
  }
  while (result.length % 7) result.push(null);
  return result;
}

function dateLabel(value, year = false) {
  const [y, m, d] = value.split("-").map(Number);
  return (year ? y + "年" : "") + m + "月" + d + "日";
}

function message(value) {
  byId("notice").textContent = value || "";
  byId("notice").hidden = !value;
}

function cutoffIndex(data) {
  if (data.range !== 3) return data.range;
  return data.trend.length === 1 ? 0 : data.trend.length <= 7 ? 1 : 2;
}

function shiftDay(iso, delta) {
  const d = new Date(iso + "T00:00:00Z");
  d.setUTCDate(d.getUTCDate() + delta);
  return d.toISOString().slice(0, 10);
}

function refreshDate() {
  return report?.range !== 3 && report?.date === report?.today ? "" : report?.date;
}

function request(range, date = "", step = 0, drill = false, auto = false, end = report?.end, fresh = false) {
  if (!bridge) return;
  if (!auto) byId("report").setAttribute("aria-busy", "true");
  // 从边界翻出时，也允许用户立刻点反方向。每一步能否执行以返回的报表为准。
  if (step) byId(step < 0 ? "next" : "previous").disabled = false;
  if (pending) {
    if (step) pendingSteps.push(step);
    else if (!auto) {
      pendingSteps.length = 0;
      queued = [range, date, step, drill, false, end, fresh];
    }
    return;
  }
  pending = true;
  focusDay = drill;
  automatic = auto;
  const query = legacyHost ? [range, date, step] : [range, date, step, mode.value];
  if (range === 3) query.push(end);
  const refresh = fresh && live && ["9", "10", "11"].includes(hostVersion);
  const withTimeline = onDemand && detail && !range && !step && (date || report?.today) === report?.date;
  bridge.postMessage((refresh ? "refresh:" : "") + (withTimeline ? "timeline:" : "") + query.join("|"));
}

function updateNavigation(data) {
  periods.forEach(button => button.setAttribute("aria-pressed", String(Number(button.dataset.range) === data.range)));
  byId("custom").setAttribute("aria-pressed", String(data.range === 3));
  for (const [id, labels] of [["previous", previousCaptions], ["next", nextCaptions]]) {
    const step = byId(id);
    step.title = labels[data.range];
    step.setAttribute("aria-label", step.title);
    step.disabled = !data[id];
  }
  byId("current").hidden = data.current;
  byId("current").textContent = data.range === 3 ? currentCaptions[3] : "回到" + currentCaptions[data.range];
  const [year, month] = data.start.split("-").map(Number);
  const start = dateLabel(data.start, true);
  byId("date").textContent = [
    start + (data.current ? " · 今天" : ""),
    start + " – " + dateLabel(data.end, data.start.slice(0, 4) !== data.end.slice(0, 4)),
    year + "年" + month + "月",
    data.start === data.end ? start : start + " – " + dateLabel(data.end, data.start.slice(0, 4) !== data.end.slice(0, 4))
  ][data.range];
}

function updateOverview(data) {
  byId("total").replaceChildren(...durationParts(data.seconds).map(([value, unit]) => {
    const part = element("span", "total-value");
    part.append(element("span", "total-number", value), element("span", "total-unit", unit));
    return part;
  }));
  byId("activity-title").textContent = data.current && data.range !== 3 ?
    ["今日前台用时", "本周前台用时", "本月前台用时"][data.range] : "前台使用时长";
  byId("total").title = fullTime(data.seconds);
  const count = data.trend.filter(item => item.seconds > 0).length;
  const summary = byId("summary");
  summary.textContent = !count || data.range === 0 ? "" :
    count + " 天有记录" + (count > 1 ? " · 使用日均 " + rankDuration(data.seconds / count) : "");
  const previous = data.comparison;
  const change = byId("comparison");
  change.hidden = !previous?.seconds || !data.seconds;
  if (change.hidden) return;
  const diff = Math.round(data.seconds - previous.seconds);
  const label = ["前一天", "上周同期", data.current ? "上月同期" : "上月全月", "前一段"][data.range];
  // Today's running total and yesterday's completed day aren't like-for-like.
  change.textContent = data.current && !data.range ? "昨天全天 " + rankDuration(previous.seconds) :
    "比" + label + (diff === 0 ? "持平" : (diff > 0 ? "多 " : "少 ") + rankDuration(Math.abs(diff)));
  change.title = previous.start + (previous.start === previous.end ? "" : " 至 " + previous.end) + " · " + fullTime(previous.seconds);
}
function updateCalendar(data) {
  const records = new Map(data.trend.map(item => [item.date, item.seconds]));
  const max = Math.max(0, ...records.values());
  byId("calendar-maximum").textContent = max ? "最高 " + compactDuration(max) : "暂无记录";
  byId("calendar-days").classList.toggle("custom-days", data.range === 3);
  byId("calendar-days").replaceChildren(...calendarDates(data.start, data.end).map(date => {
    if (!date) {
      const spacer = element("span", "calendar-spacer");
      spacer.setAttribute("aria-hidden", "true");
      return spacer;
    }
    const future = date > data.today;
    const seconds = records.get(date) ?? 0;
    const dateText = dateLabel(date, true);
    const description = future ? "尚未到达" : seconds > 0 ? duration(seconds, true) : "无记录";
    const cell = element("button", "calendar-day");
    cell.type = "button";
    cell.disabled = future;
    cell.title = dateText + " · " + description;
    cell.setAttribute("aria-label", cell.title);
    cell.dataset.level = String(seconds > 0 ? Math.ceil(seconds / max * 4) : 0);
    if (date === data.today) cell.setAttribute("aria-current", "date");
    const showMonth = data.range === 3 && (date === data.start || date.endsWith("-01") || date === data.end);
    cell.append(element("span", "calendar-number", showMonth ? Number(date.slice(5, 7)) + "/" + Number(date.slice(-2)) : Number(date.slice(-2))));
    if (seconds > 0) {
      const time = element("span", "calendar-duration", compactDuration(seconds));
      const minutes = Math.floor(Math.round(seconds) / 60);
      time.dataset.short = minutes >= 60 ? Math.floor(minutes / 60) + ":" + String(minutes % 60).padStart(2, "0") :
        minutes ? minutes + "分" : "<1分";
      cell.append(time);
    }
    cell.addEventListener("click", () => request(0, date, 0, true));
    return cell;
  }));
}

function updateActivity(data) {
  const monthly = data.range >= 2;
  const chart = byId("chart");
  const axis = byId("axis");
  byId("activity").hidden = !monthly && !data.seconds;
  byId("calendar").hidden = !monthly;
  byId("bars").hidden = monthly || !data.seconds;
  if (byId("activity").hidden) return;
  byId("chart-title").textContent = ["按小时", "按天", "使用日历", "使用日历"][data.range];
  const hint = byId("chart-hint");
  if (monthly) {
    hint.textContent = "点日期看当天";
    updateCalendar(data);
    return;
  }
  const peakValue = Math.max(0, ...data.trend.map(item => item.seconds));
  const peak = data.trend.findIndex(item => item.seconds === peakValue);
  const step = data.range ? 3600 : 300;
  const maximum = Math.max(1, Math.ceil(peakValue / (2 * step))) * 2 * step;
  const unit = data.range ? "时" : "分";
  byId("scale").replaceChildren(...[maximum, maximum / 2, 0].map(value =>
    element("span", "", value ? value / (data.range ? 3600 : 60) + unit : "0")));
  const peakHint = peakValue ? "高峰 " + data.trend[peak].label + " · " + rankDuration(peakValue) : "";
  hint.textContent = peakHint;
  const slots = data.trend.map((item, index) => {
    const description = item.label + " · " + fullTime(item.seconds);
    const jump = !data.range && item.seconds > 0 && (data.timelineDeferred || data.timeline.length > 0);
    const slot = element(data.range || jump ? "button" : "div", "slot");
    slot.title = description + (jump ? " · 查看对应时段" : "");
    slot.setAttribute("aria-label", slot.title);
    for (const event of ["mouseenter", "focus"]) slot.addEventListener(event, () => { hint.textContent = description; });
    for (const event of ["mouseleave", "blur"]) slot.addEventListener(event, () => { hint.textContent = peakHint; });
    if (data.range) {
      slot.type = "button";
      slot.addEventListener("click", () => request(0, item.date, 0, true));
    } else if (jump) {
      slot.type = "button";
      slot.addEventListener("click", () => openTimeline(index));
    } else {
      slot.setAttribute("role", "img");
    }
    const bar = element("span", "bar");
    bar.classList.toggle("zero", !item.seconds);
    bar.classList.toggle("accent", peakValue > 0 && index === peak);
    bar.style.height = percent(item.seconds, maximum);
    bar.setAttribute("aria-hidden", "true");
    slot.append(bar);
    return slot;
  });
  const columns = "repeat(" + slots.length + ", minmax(0, 1fr))";
  chart.style.gridTemplateColumns = columns;
  chart.replaceChildren(...slots);

  axis.classList.toggle("date-axis", Boolean(data.range));
  if (data.range) {
    axis.style.gridTemplateColumns = columns;
    axis.replaceChildren(...data.trend.map(item => {
      const tick = element("span", "date-tick", item.label);
      tick.dataset.short = item.date.slice(5).split("-").map(Number).join("/");
      return tick;
    }));
  } else {
    axis.replaceChildren(...["00:00", "06:00", "12:00", "18:00", "24:00"]
      .map(label => element("span", "", label)));
  }
}

// Always use the unrounded total for the selected period, after grouping.
function shortlist(items, range) {
  const long = items.filter(item => item.seconds >= cutoffs[range]);
  return long.length ? long : items.slice(0, 3);
}

function rankDuration(seconds) {
  if (seconds < 1) return "不足 1 秒";
  return durationParts(Math.floor(seconds)).filter(([value]) => value)
    .map(([value, unit]) => value + " " + unit).join(" ");
}

function selectRows(items, range, query, showAll, toggle, note, unit) {
  const limit = cutoffLabels[range];
  const visible = shortlist(items, range);
  const rest = items.slice(visible.length);
  const fallback = items.length > 0 && items[0].seconds < cutoffs[range];
  const matches = query ? items.filter(item => item.name.toLowerCase().includes(query) ||
    item.parts?.some(part => part.name.toLowerCase().includes(query))) : items;
  const subtotal = values => values.reduce((sum, item) => sum + item.seconds, 0);
  toggle.hidden = Boolean(query) || !rest.length;
  toggle.setAttribute("aria-expanded", String(showAll && !toggle.hidden));
  toggle.textContent = showAll ? "收起短时" + unit :
    "展开其余 " + rest.length + " 项 · 合计 " + rankDuration(subtotal(rest));
  toggle.title = rest.length ? "其余项目均未满 " + limit : "";
  note.hidden = !items.length;
  note.textContent = query ? (matches.length ? "找到 " + matches.length + " 项 · 合计 " + rankDuration(subtotal(matches)) : "未找到匹配的" + unit) :
    fallback ? "均未满 " + limit + (showAll || !rest.length ? " · 已全部列出" : " · 先看前 " + visible.length + " 项") :
    showAll ? "已列出全部 " + items.length + " 项" :
    "累计满 " + limit + " · " + visible.length + " 项";
  return query || showAll ? matches : visible;
}

function estimateLabel(item) {
  return item.estimated > 0 ? (item.estimated >= item.seconds - 0.000001 ? "估算" : "含估算") : "";
}

function rankedName(item) {
  const label = element("span", "app-name");
  label.append(element("span", "name-text", item.name));
  if (item.estimated > 0) {
    label.append(element("small", "estimate-tag", estimateLabel(item)));
  }
  return label;
}

function updateRanking(data) {
  const query = search.value.trim().toLowerCase();
  const visible = selectRows(data.apps, cutoffIndex(data), query, expanded, more, byId("rank-note"), "项目");
  const list = byId("apps");
  const scroll = list.scrollTop;
  const empty = byId("empty-apps");
  const note = byId("rank-note");
  const count = byId("app-count");
  count.textContent = (mode.value === "known" ? "" : mode.value === "raw" ? "分开 · " : "同名 · ") +
    (visible.length < data.apps.length ? visible.length + " / " : "") + data.apps.length + " 项";
  count.title = note.textContent;
  note.hidden = !query || !data.apps.length;
  byId("clear-search").hidden = note.hidden || visible.length > 0;
  byId("ranking-head").hidden = !data.apps.length;
  if (!expanded && !more.hidden) more.textContent = "展开其余 " + (data.apps.length - visible.length) + " 项";
  empty.hidden = Boolean(data.apps.length) || Boolean(data.error);
  const duplicates = new Set();
  const seen = new Set();
  for (const app of data.apps) {
    if (seen.has(app.name)) duplicates.add(app.name);
    seen.add(app.name);
  }
  const previous = new Map([...list.children].map(row => [row.rank.id, row]));
  const focused = document.activeElement?.closest("#apps li")?.rank.id;
  const rows = visible.map(app => {
    const shortId = app.sources <= 1 && duplicates.has(app.name) ? app.id.replace(/^exe:/, "").slice(0, 6) : "";
    const icon = markerKey(data, app.id, app);
    const signature = JSON.stringify([app.name, app.kind, shortId, estimateLabel(app), icon, data.icons?.[icon]]);
    let row = previous.get(app.id);
    const image = row?.querySelector("img");
    if (!row || row.signature !== signature || (image?.complete && !image.naturalWidth)) {
      row = element("li");
      row.signature = signature;
      row.style.setProperty("--series", appColor(app.id));
      const button = element("button", "open-row");
      button.type = "button";
      button.setAttribute("aria-haspopup", "dialog");
      const name = rankedName(app);
      if (shortId) name.append(element("small", "source-count", shortId));
      button.append(appMarker(data, app.id, app), name, element("span", "amount"), element("span", "app-share"));
      button.addEventListener("click", () => showInsight(row.rank));
      row.append(button);
    }
    const old = row.rank;
    row.rank = app;
    if (old && old.seconds === app.seconds && old.estimated === app.estimated &&
        old.sources === app.sources && row.periodSeconds === data.seconds) return row;
    row.periodSeconds = data.seconds;
    const button = row.firstElementChild;
    button.style.setProperty("--share", percent(app.seconds, data.seconds));
    button.title = app.name + " · " + fullTime(app.seconds) + estimateNote(app) + " · 查看详情";
    if (app.sources > 1) {
      button.title += " · 合并 " + app.sources + " 项";
    } else if (shortId) {
      button.title += " · 条目标识 " + shortId;
    }
    const share = data.seconds ? shareLabel.format(app.seconds / data.seconds) : "0%";
    button.setAttribute("aria-label", button.title + " · 占本期 " + share);
    const time = button.querySelector(".amount");
    time.textContent = rankDuration(app.seconds);
    time.title = fullTime(app.seconds) + estimateNote(app);
    button.lastElementChild.textContent = share;
    return row;
  });
  const keep = new Set(rows);
  for (const row of previous.values()) if (!keep.has(row)) row.remove();
  rows.forEach((row, index) => {
    if (list.children[index] !== row) list.insertBefore(row, list.children[index] || null);
  });
  if (focused) rows.find(row => row.rank.id === focused)?.firstElementChild.focus({ preventScroll: true });
  list.scrollTop = scroll;
}

function openSites() {
  if (!report?.chrome) return;
  sitesExpanded = false;
  siteSearch.value = "";
  byId("domains").scrollTop = 0;
  updateSites(report);
  dialog.showModal();
  dialog.scrollTop = 0;
}

function missingHelp(chrome, unknown) {
  const today = Math.min(unknown, chrome.todayUnassigned || 0);
  const past = unknown - today;
  const early = Math.min(past, chrome.beforeSampling || 0);
  const parts = [];
  if (chrome.todayUnassigned != null && unknown > 0.0001) {
    parts.push("今天未归类 " + fullTime(today) + (past > 0.0001 ? "，此前 " + fullTime(past) : "") + "。");
  }
  if (early > 0.0001) parts.push("首次采样日之前，有 " + fullTime(early) + " 无法核实域名。");
  if (unknown - early > 0.0001) {
    const amount = early || chrome.todayUnassigned == null ? (early ? "另有 " : "有 ") + fullTime(unknown - early) + " " : "";
    parts.push(amount + "缺少有效域名，可能是浏览器内部页面、网页加载中或扩展未连接。");
  }
  return parts.join("") + "这些时间已计入总用时。";
}

function siteStatus(status) {
  return ({
    preview: "只读预览", isolated: "隔离测试 · 不接收真实数据", off: "网站统计未开启",
    connected: "已连接 Chrome 扩展", waiting: "等待 Chrome 扩展连接"
  })[status] || status.slice(status.indexOf(":") + 1);
}

function updateSites(data) {
  const { total, sites, status, warning } = data.chrome;
  const known = sites.reduce((sum, row) => sum + row.seconds, 0);
  const unknown = Math.max(0, total - known);
  byId("missing-sites").hidden = unknown <= 0.0001;
  byId("missing-info").textContent = missingHelp(data.chrome, unknown);
  byId("estimate-about").hidden = !data.chrome.estimated;
  byId("site-period").textContent = byId("date").textContent +
    (data.chrome.estimated > 0 ? " · 其中估算 " + fullTime(data.chrome.estimated) : "");
  for (const [key, seconds] of [["total", total], ["known", known], ["unknown", unknown]]) {
    const label = byId("site-" + key);
    label.textContent = seconds >= 1 ? duration(seconds, true) : seconds > 0.0001 ? "不足 1 秒" : "0 秒";
    label.title = duration(seconds, true);
  }
  byId("site-warning").hidden = !warning;
  byId("site-warning").textContent = warning || "";
  byId("site-empty").hidden = Boolean(sites.length);
  byId("site-results").hidden = !sites.length;
  const list = byId("domains");
  const scroll = list.scrollTop;
  const query = siteSearch.value.trim().toLowerCase();
  const rows = selectRows(sites, cutoffIndex(data), query, sitesExpanded, byId("more-sites"), byId("site-note"), "网站");
  list.replaceChildren(...rows.map(site => {
    const row = element("li");
    row.style.setProperty("--series", appColor(site.name));
    const label = rankedName(site);
    label.title = site.name + estimateNote(site);
    const time = element("span", "amount", rankDuration(site.seconds));
    time.title = fullTime(site.seconds) + estimateNote(site);
    const share = element("span", "app-share", shareLabel.format(site.seconds / total));
    share.title = "占 Chrome 总用时";
    row.append(appMarker(data, "site:" + site.name), label, time, share);
    return row;
  }));
  list.scrollTop = scroll;
  const sample = data.chrome.lastSample;
  byId("site-sample").textContent = (sample ? "本次启动最近采样 " + sample :
    "本次启动尚未收到有效网页采样") + (data.chrome.pending ? " · 等待保存" : "");
  const control = byId("site-switch");
  const passive = status === "isolated" || status === "preview";
  const on = status === "connected" || status === "waiting" || status.startsWith("on:");
  control.hidden = passive;
  control.dataset.action = on ? "sites-off" : "sites-on";
  control.textContent = on ? "停止接收" : "开启本机接收";
  byId("site-status").textContent = siteStatus(status);
  byId("site-instructions").hidden = passive || status === "connected";
  byId("site-instructions").textContent = passive ? "请在新版正式程序中开启网站统计。" :
    !on ? "自愿开启。先开启本机接收，再手动加载随程序提供的扩展。" :
    status === "connected" ? "仅统计获得焦点的普通网页。已打开的网页可能需要刷新。" :
    "打开 chrome://extensions，启用开发者模式，点“加载已解压的扩展程序”，选择程序旁的 chrome-extension 文件夹，再刷新网页。已加载可等约 1 分钟重连。";
}

byId("open-sites").addEventListener("click", openSites);
byId("close-sites").addEventListener("click", () => dialog.close());
dialog.addEventListener("close", () => {
  siteSearch.value = "";
  byId("domains").replaceChildren();
});
siteSearch.addEventListener("input", () => {
  byId("domains").scrollTop = 0;
  updateSites(report);
});
byId("more-sites").addEventListener("click", () => {
  sitesExpanded = !sitesExpanded;
  byId("domains").scrollTop = 0;
  updateSites(report);
});
byId("site-switch").addEventListener("click", event => {
  if (!bridge || !live || pending || !dialog.open || event.target.hidden) return;
  pending = true;
  automatic = false;
  bridge.postMessage((onDemand && detail ? "timeline:" : "") + event.target.dataset.action);
});

function openTimeline(hour = null) {
  if (!report || report.range || detail) return;
  detail = true;
  timelineHour = hour;
  jumpPending = hour !== null;
  timelineToggle.focus({ preventScroll: true });
  if (report.timelineDeferred) {
    timelineToggle.textContent = "正在读取…";
    request(0, report.date);
  } else updateTimeline(report);
}

function resetTimeline() {
  detail = false;
  timelineHour = null;
  jumpPending = false;
}

let renderedTimeline = null;
function updateTimeline(data) {
  const daily = data.range === 0 && data.seconds > 0;
  const available = data.timelineDeferred || data.timeline.length > 0;
  const visible = daily && detail && data.timeline.length > 0;
  byId("timeline").hidden = !daily || (!visible && !data.legacy);
  timelineToggle.hidden = !daily || !available;
  byId("chart-hint").hidden = visible;
  const table = byId("timeline-table");
  const scroll = renderedTimeline ? table.scrollTop : 0;
  table.hidden = byId("timeline-chart").hidden = !visible;
  if (!visible) {
    renderedTimeline = null;
    byId("track").replaceChildren();
    byId("intervals").replaceChildren();
  }
  if (!daily) return;
  byId("bars").hidden = visible;
  byId("chart-title").textContent = visible ? "当日时间线" : "按小时";
  timelineToggle.setAttribute("aria-expanded", String(visible));
  timelineToggle.textContent = visible ? "返回按小时" : "查看时间线";
  timelineToggle.title = visible ? "查看小时分布" : "查看当天的使用时段";
  byId("timeline-note").textContent = data.legacy
    ? (available ? "部分早期记录只有按小时汇总，未保存具体起止时间。" : "这一天只有按小时汇总的早期记录，未保存具体起止时间。")
    : "共 " + data.timeline.length + " 段。";
  if (data.chrome?.total > 0) byId("timeline-note").textContent += " 网站仅有每日总时长，在这里合并显示为「网页浏览」。";
  byId("timeline-note").hidden = !data.legacy && !visible;
  if (!visible) return;
  // During live updates the last interval usually grows while earlier rows stay identical.
  const track = byId("track");
  const body = byId("intervals");
  let keep = 0;
  while (renderedTimeline && keep < data.timeline.length) {
    const item = data.timeline[keep];
    const old = renderedTimeline.timeline[keep];
    if (!old || old.id !== item.id || old.name !== item.name || old.position !== item.position ||
        old.width !== item.width || old.seconds !== item.seconds || old.start !== item.start || old.end !== item.end ||
        renderedTimeline.icons?.[item.id] !== data.icons?.[item.id]) break;
    keep++;
  }
  while (body.children.length > keep) {
    body.lastElementChild.remove();
    track.lastElementChild.remove();
  }
  const bars = document.createDocumentFragment();
  const rows = document.createDocumentFragment();
  for (let i = keep; i < data.timeline.length; i++) {
    const item = data.timeline[i];
    const color = appColor(item.id);
    const bar = element("span", "segment");
    bar.style.setProperty("--series", color);
    bar.title = item.name + " · " + item.start + " – " + item.end;
    bar.style.left = percent(item.position, 86400);
    bar.style.width = percent(item.width, 86400);
    bars.append(bar);
    const row = element("tr");
    if (timelineHour !== null && item.position < (timelineHour + 1) * 3600 &&
        item.position + item.width > timelineHour * 3600) row.classList.add("hour-match");
    const name = element("td");
    const label = element("span", "interval-app");
    label.style.setProperty("--series", color);
    label.append(appMarker(data, item.id, item), element("span", "", item.name));
    name.append(label);
    row.append(name, element("td", "", item.start + " – " + item.end),
      element("td", "amount", duration(item.seconds, true)));
    rows.append(row);
  }
  track.append(bars);
  body.append(rows);
  renderedTimeline = data;
  table.scrollTop = scroll;
  if (timelineHour !== null) {
    const first = body.querySelector(".hour-match");
    const hour = String(timelineHour).padStart(2, "0") + ":00";
    byId("chart-title").textContent = "当日时间线 · " + hour;
    if (!first) byId("timeline-note").textContent = "这一小时只有汇总，以下为当天其他时段。";
    if (jumpPending && first) {
      table.scrollTop += first.getBoundingClientRect().top - table.getBoundingClientRect().top -
        table.querySelector("thead").offsetHeight;
    }
    jumpPending = false;
  }
}

const dates = byId("dates");
const startField = byId("date-from");
const endField = byId("date-to");
const insight = byId("insight");
let currentRow = null;
let trend = [];
let days = 7;

for (const button of document.querySelectorAll("[data-close]")) {
  button.addEventListener("click", () => button.closest("dialog").close());
}
byId("custom").addEventListener("click", () => {
  if (!report) return;
  startField.max = endField.max = report.today;
  startField.value = report.start;
  endField.value = report.end > report.today ? report.today : report.end;
  byId("dates-note").textContent = "包含开始和结束两天。";
  dates.showModal();
});
for (const button of document.querySelectorAll("[data-span]")) {
  button.addEventListener("click", () => {
    startField.value = shiftDay(report.today, 1 - Number(button.dataset.span));
    endField.value = report.today;
    byId("dates-note").textContent = "包含开始和结束两天。";
  });
}
byId("apply-dates").addEventListener("click", () => {
  if (!startField.reportValidity() || !endField.reportValidity()) return;
  if (startField.valueAsNumber > endField.valueAsNumber) {
    byId("dates-note").textContent = "开始日期不能晚于结束日期。";
    return;
  }
  dates.close();
  request(3, startField.value, 0, false, false, endField.value);
});

function estimateNote(row) {
  return row.estimated > 0 ? " · 其中估算 " + fullTime(row.estimated) : "";
}

function fullTime(seconds) {
  return seconds > 0 && seconds < 1 ? "不足 1 秒" : duration(Math.floor(seconds), true);
}

function breakdownLine(name, value, badge = "", key = "") {
  const line = element("div", "breakdown-line");
  if (key) line.append(appMarker(report, key));
  if (badge) line.append(element("span", "badge", badge));
  line.append(element("span", "source-label", name), element("span", "amount", value));
  return line;
}

function renderAppTimes(intervals) {
  const intervalBox = byId("app-intervals");
  intervalBox.hidden = !intervals.length;
  intervalBox.open = false;
  intervalBox.querySelector("summary").textContent = "查看当天软件使用时段 · " + intervals.length + " 段";
  byId("app-times").replaceChildren(...intervals.map(item =>
    breakdownLine(item.start + " – " + item.end + "  " + item.name, fullTime(item.seconds))));
}

function detailDate() {
  return report.end > report.today ? report.today : report.end;
}

function showInsight(row) {
  if (!report || !bridge) return;
  currentRow = row;
  trend = [];
  byId("insight-name").replaceChildren(appMarker(report, row.id, row), document.createTextNode(row.name));
  byId("insight-period").textContent = byId("date").textContent;
  byId("insight-total").textContent = fullTime(row.seconds);
  byId("insight-share").textContent = "占本期 " + shareLabel.format(row.seconds / report.seconds) + estimateNote(row);
  const sources = byId("sources");
  sources.hidden = row.kind !== "group" && row.sources < 2;
  sources.replaceChildren(...row.parts.map(part => breakdownLine(part.name +
    (part.count > 1 ? " · " + part.count + " 个版本" : ""), fullTime(part.seconds) + estimateNote(part),
    part.key.startsWith("site:") ? "网站" : "软件", part.key)));
  const ids = new Set(row.parts.filter(part => part.key.startsWith("app:")).map(part => part.id));
  const hasSites = row.parts.some(part => part.key.startsWith("site:"));
  const needTimes = !report.range && report.timelineDeferred && ids.size > 0;
  renderAppTimes(report.timeline.filter(item => ids.has(item.id)));
  byId("insight-help").textContent = row.kind === "unknown" ?
    missingHelp(report.chrome, row.seconds) :
    (hasSites ? "网站只记录每天的总时长。" : "") +
    (!report.range && ids.size && report.legacy ? "部分早期记录没有具体起止时间。" : "点柱形查看当天排行。");
  const action = byId("insight-merge");
  action.hidden = !live || report.groupsBlocked || !row.parts.length;
  action.textContent = row.kind === "group" ? "编辑分组" : "设置合并";
  byId("trend-plot").replaceChildren();
  byId("trend-labels").replaceChildren();
  byId("trend-info").textContent = "正在读取每日用时…";
  insight.showModal();
  insight.scrollTop = 0;
  bridge.postMessage([needTimes ? "day-detail" : "detail", detailDate(), report.mode, row.id].join("|"));
}

function showTrend() {
  const values = trend.slice(-days);
  document.querySelectorAll("[data-days]").forEach(button =>
    button.setAttribute("aria-pressed", String(Number(button.dataset.days) === days)));
  if (!values.length) return;
  const max = Math.max(1, ...values.map(v => v.seconds));
  const total = values.reduce((sum, v) => sum + v.seconds, 0);
  const count = values.filter(v => v.seconds > 0).length;
  const info = byId("trend-info");
  const estimated = values.reduce((sum, v) => sum + (v.estimated || 0), 0);
  const samePeriod = values[0].date === report.start && values[values.length - 1].date === report.end;
  const base = count ? count + " 天有使用" + (samePeriod ? "" : " · 共 " + fullTime(total) + estimateNote({ estimated })) +
    (count > 1 ? " · 使用日均 " + rankDuration(total / count) : "") : "这段时间没有使用记录";
  info.textContent = base;
  const plot = byId("trend-plot");
  plot.style.gridTemplateColumns = "repeat(" + days + ", minmax(0, 1fr))";
  plot.replaceChildren(...values.map(v => {
    const button = element("button", "slot");
    button.type = "button";
    button.title = dateLabel(v.date, true) + " · " + (!v.recorded ? "当天无记录" : fullTime(v.seconds) + estimateNote(v));
    button.setAttribute("aria-label", button.title);
    const bar = element("span", "bar" + (v.seconds === max ? " accent" : !v.seconds ? " zero" : ""));
    bar.style.height = percent(v.seconds, max);
    button.append(bar);
    for (const action of ["mouseenter", "focus"]) button.addEventListener(action, () => { info.textContent = button.title; });
    for (const action of ["mouseleave", "blur"]) button.addEventListener(action, () => { info.textContent = base; });
    button.addEventListener("click", () => { insight.close(); request(0, v.date); });
    return button;
  }));
  const ticks = days === 7 ? values : [values[0], values[14], values[29]];
  byId("trend-labels").replaceChildren(...ticks.map(v => element("span", "", dateLabel(v.date))));
}
for (const button of document.querySelectorAll("[data-days]")) {
  button.addEventListener("click", () => { days = Number(button.dataset.days); showTrend(); });
}

const groupsDialog = byId("groups");
const groupForm = byId("group-form");
const groupList = byId("group-list");
const groupConfirm = byId("confirm-groups");
const memberList = byId("member-list");
const memberSearch = byId("member-search");
const groupName = byId("group-name");
let editingIndex = -1;
let savingGroups = false;
let selected = new Set();
let candidates = new Map();
let owners = new Map();
let preselect = null;

function groupFeedback(value) {
  byId("group-error").textContent = value;
  byId("group-error").hidden = !value;
}

function groupScreen(screen, text) {
  groupList.hidden = groupList !== screen;
  groupForm.hidden = groupForm !== screen;
  groupConfirm.hidden = groupConfirm !== screen;
  byId("group-help").textContent = text;
  groupFeedback("");
  groupsDialog.scrollTop = 0;
}

function listGroups() {
  groupScreen(groupList, preselect ? "将「" + preselect.slice(preselect.indexOf(":") + 1) + "」加入现有分组或新建分组，保存后生效。" :
    "组内软件和网站在所有日期合并显示。分开查看或解散分组，原始记录仍会保留。");
  const saved = byId("saved-groups");
  saved.replaceChildren(...report.groups.map((g, i) => {
    const line = element("div", "saved-rule");
    const summary = element("div");
    summary.append(element("strong", "", g.name),
      element("p", "muted", g.members.map(k => k.slice(k.indexOf(":") + 1)).join("、")));
    const edit = element("button", "plain soft", preselect ? "加入此组" : "编辑");
    edit.type = "button";
    edit.setAttribute("aria-label", edit.textContent + " " + g.name);
    edit.addEventListener("click", () => editGroup(i));
    line.append(summary, edit);
    return line;
  }));
  if (!report.groups.length) saved.append(element("p", "empty", "还没有分组。"));
  byId("reset-groups").hidden = Boolean(preselect) || JSON.stringify(report.groups) === JSON.stringify(report.defaults);
}

function openGroups(row = null) {
  if (!report || !live || savingGroups) return;
  preselect = row?.parts[0]?.key || null;
  const index = report.groups.findIndex(g => g.members.includes(preselect));
  if (index >= 0) preselect = null;
  listGroups();
  groupsDialog.showModal();
  if (index >= 0) editGroup(index);
}

function editGroup(index) {
  editingIndex = index;
  const rule = report.groups[index];
  groupScreen(groupForm, "至少选两项。网站按完整域名匹配，软件按显示名称匹配。");
  groupName.value = rule?.name || "";
  selected = new Set(rule?.members || []);
  if (preselect) selected.add(preselect);
  candidates = new Map();
  owners = new Map();
  for (const row of report.apps) {
    for (const p of row.parts) candidates.set(p.key, (candidates.get(p.key) || 0) + p.seconds);
  }
  for (const [i, group] of report.groups.entries()) {
    for (const key of group.members) {
      if (!candidates.has(key)) candidates.set(key, 0);
      if (i !== index) owners.set(key, group.name);
    }
  }
  for (const group of report.defaults) {
    for (const key of group.members) if (!candidates.has(key)) candidates.set(key, 0);
  }
  memberSearch.value = "";
  byId("manual").hidden = true;
  byId("manual-toggle").setAttribute("aria-expanded", "false");
  byId("manual-value").value = "";
  byId("remove-group").hidden = !rule;
  renderMembers();
  groupName.focus();
}

function updateMemberCount() {
  byId("member-count").textContent = "已选 " + selected.size + " 项";
}

function renderMembers() {
  const term = memberSearch.value.trim().toLowerCase();
  updateMemberCount();
  const keys = [...candidates.keys()].filter(key => key.slice(key.indexOf(":") + 1).toLowerCase().includes(term));
  const priority = k => selected.has(k) ? 0 : owners.has(k) ? 2 : 1;
  keys.sort((a, b) => priority(a) - priority(b) || candidates.get(b) - candidates.get(a));
  memberList.replaceChildren(...keys.map(key => {
    const line = element("label", "member");
    const check = element("input");
    check.type = "checkbox";
    check.checked = selected.has(key);
    check.value = key;
    check.disabled = owners.has(key);
    check.addEventListener("change", () => {
      if (check.checked) selected.add(key); else selected.delete(key);
      updateMemberCount();
      groupFeedback("");
    });
    const name = key.slice(key.indexOf(":") + 1);
    const value = owners.has(key) ? "已归入 " + owners.get(key) : candidates.get(key) ? rankDuration(candidates.get(key)) : "本期无记录";
    line.append(check);
    line.append(appMarker(report, key));
    line.append(element("span", "badge", key.startsWith("app:") ? "软件" : "网站"),
      element("span", "source-label", name), element("span", "muted", value));
    return line;
  }));
  if (!keys.length) memberList.append(element("p", "empty", "未找到成员，可以手动添加。"));
  memberList.scrollTop = 0;
}

function addMember() {
  const type = byId("manual-type").value;
  let value = byId("manual-value").value.trim();
  if (type === "site") {
    value = value.toLowerCase().replace(/\.$/, "");
    if (value.length > 253 || !value.includes(".") || !/[a-z]/.test(value.split(".").pop()) ||
        !value.split(".").every(s => /^[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?$/.test(s)))
      return groupFeedback("请输入完整域名，例如 study.test，去掉协议、路径和端口。");
  } else if (!value || value.length > 508 || /^(google chrome|chrome|谷歌浏览器)$/i.test(value)) {
    return groupFeedback("请输入软件在排行中的完整名称。浏览器请按网站添加。");
  }
  const key = type + ":" + value;
  if (owners.has(key)) return groupFeedback("已归入「" + owners.get(key) + "」。");
  if (!candidates.has(key)) candidates.set(key, 0);
  selected.add(key);
  byId("manual-value").value = memberSearch.value = "";
  groupFeedback("");
  renderMembers();
}

function setSaving(value) {
  savingGroups = value;
  groupsDialog.setAttribute("aria-busy", String(value));
  for (const child of groupsDialog.children) child.inert = value;
}

function saveRules(rules) {
  if (!live || !bridge || savingGroups) return;
  if (pending) return groupFeedback("正在刷新排行，请稍后再试。");
  const json = JSON.stringify(rules);
  if (json.length > 65520) return groupFeedback("分组数量过多，请精简后再保存。");
  groupFeedback("");
  setSaving(true);
  pending = true;
  automatic = false;
  bridge.postMessage((onDemand && detail ? "timeline:" : "") + "groups:" + json);
}

function confirmRules(text, rules, back) {
  groupScreen(groupConfirm, "");
  byId("confirm-text").textContent = text;
  byId("confirm-no").onclick = back;
  byId("confirm-yes").onclick = () => saveRules(rules);
  byId("confirm-no").focus();
}

byId("manage").hidden = !live;
byId("manage").addEventListener("click", () => openGroups());
byId("insight-merge").addEventListener("click", () => { insight.close(); openGroups(currentRow); });
byId("new-group").addEventListener("click", () => editGroup(-1));
byId("cancel-group").addEventListener("click", listGroups);
memberSearch.addEventListener("input", renderMembers);
byId("manual-toggle").addEventListener("click", event => {
  const manual = byId("manual");
  manual.hidden = !manual.hidden;
  event.currentTarget.setAttribute("aria-expanded", String(!manual.hidden));
  if (!manual.hidden) byId("manual-value").focus();
});
byId("manual-type").addEventListener("change", event => {
  byId("manual-value").placeholder = event.target.value === "app" ? "软件显示名称" : "例如 study.test";
});
byId("manual-add").addEventListener("click", addMember);
byId("manual-value").addEventListener("keydown", event => { if (event.key === "Enter" && !event.isComposing) addMember(); });
byId("reset-groups").addEventListener("click", () =>
  confirmRules("恢复默认的「ChatGPT + Codex」分组并解散其他分组？所有使用记录都会保留。", report.defaults, listGroups));
byId("remove-group").addEventListener("click", () => {
  const text = byId("group-help").textContent;
  confirmRules("解散「" + report.groups[editingIndex].name + "」？成员将分开显示，使用记录会保留。",
    report.groups.filter((g, index) => index !== editingIndex), () => groupScreen(groupForm, text));
});
byId("save-group").addEventListener("click", () => {
  const name = groupName.value.trim();
  if (!name) return groupFeedback("请填写分组名称。");
  if (selected.size < 2) return groupFeedback("请至少选择两个成员。");
  if (report.groups.some((g, i) => i !== editingIndex && g.name.toLowerCase() === name.toLowerCase()))
    return groupFeedback("已有同名分组，请换一个名称。");
  const rules = [...report.groups];
  rules[editingIndex < 0 ? rules.length : editingIndex] = { name, members: [...selected] };
  saveRules(rules);
});
groupsDialog.addEventListener("cancel", event => { if (savingGroups) event.preventDefault(); });

function receive({ data }) {
  if (data.detailError) {
    if (insight.open) byId("trend-info").textContent = "详情暂时无法读取，请关闭后重试。";
    return;
  }
  if (data.detailId) {
    if (insight.open && currentRow?.id === data.detailId &&
        (!data.detailDate || data.detailDate === detailDate()) && (!data.detailMode || data.detailMode === report.mode)) {
      if (data.intervals) renderAppTimes(data.intervals);
      trend = data.trend;
      showTrend();
    }
    return;
  }
  if (insight.open && data.requestError && !pending) {
    byId("trend-info").textContent = "趋势暂时无法读取，请关闭后重试。";
    return;
  }
  if (savingGroups) {
    setSaving(false);
    pending = false;
    if (data.groupError || data.requestError) {
      groupFeedback(data.groupError || "暂时无法刷新分组，请重试。");
      return;
    }
    groupsDialog.close();
    search.value = "";
    if (data.mode === "raw") {
      mode.value = "known";
      request(data.range, data.date, 0, false, false, data.end);
      return;
    }
  }
  pending = false;
  if (queued) {
    const next = queued;
    queued = null;
    request(...next);
    return;
  }
  // 连点只记方向，用上一步的新日期和区间继续。到达边界后仍可往回翻。
  while (pendingSteps.length) {
    const step = pendingSteps.shift();
    if (!data[step < 0 ? "previous" : "next"]) continue;
    request(data.range, data.date, step, false, false, data.end);
    return;
  }
  byId("report").setAttribute("aria-busy", "false");
  if (data.requestError) {
    if (report) {
      mode.value = report.mode;
      updateNavigation(report);
    }
    if (detail && report?.timelineDeferred) {
      resetTimeline();
      updateTimeline(report);
    }
    message("暂时无法读取记录，请在「更多」中点「刷新记录」重试。");
    return;
  }
  const previousReport = report;
  report = data;
  mode.value = data.mode || "known";
  if (detail && data.timelineDeferred) resetTimeline();
  if (data.range !== previousReport?.range || data.start !== previousReport?.start || data.end !== previousReport?.end) {
    expanded = sitesExpanded = false;
    resetTimeline();
    byId("apps").scrollTop = 0;
  }
  updateNavigation(data);
  message(data.error || data.saveError || data.chrome?.warning || "");
  byId("manage").disabled = Boolean(data.groupsBlocked);
  const sitesButton = byId("open-sites");
  sitesButton.classList.toggle("connected", data.chrome?.status === "connected" && !data.chrome?.blocked);
  sitesButton.classList.toggle("issue", Boolean(data.chrome?.blocked || data.chrome?.status === "waiting"));
  if (data.chrome) {
    sitesButton.title = data.chrome.blocked ? data.chrome.warning : siteStatus(data.chrome.status);
    sitesButton.setAttribute("aria-label", "网站统计，" + sitesButton.title);
  }
  if (live) {
    const status = byId("tracking-status");
    const text = data.status || "正在记录";
    status.classList.toggle("active", text === "正在记录");
    if (status.textContent !== text) status.textContent = text;
  }
  byId("content").hidden = Boolean(data.error);
  byId("open-sites").hidden = !data.chrome || Boolean(data.error);
  if (data.error) {
    if (dialog.open) dialog.close();
    return;
  }
  if (automatic && previousReport && !previousReport.error &&
      data.today === previousReport.today && data.date === previousReport.date &&
      data.range === previousReport.range && data.mode === previousReport.mode &&
      data.seconds === previousReport.seconds && data.timelineDeferred === previousReport.timelineDeferred &&
      data.legacy === previousReport.legacy && data.timeline.length === previousReport.timeline.length &&
      JSON.stringify(data.apps) === JSON.stringify(previousReport.apps) &&
      JSON.stringify(data.chrome) === JSON.stringify(previousReport.chrome) &&
      JSON.stringify(data.icons) === JSON.stringify(previousReport.icons) &&
      JSON.stringify(data.comparison) === JSON.stringify(previousReport.comparison)) return;
  updateOverview(data);
  updateActivity(data);
  updateRanking(data);
  if (dialog.open) updateSites(data);
  updateTimeline(data);
  if (focusDay && data.range === 0) {
    const target = data.seconds ? byId("activity-title") : periods[0];
    target.focus({ preventScroll: true });
    window.scrollTo(0, 0);
  }
}

byId("clear-search").addEventListener("click", () => {
  search.value = "";
  updateRanking(report);
  search.focus();
});
search.addEventListener("input", () => {
  byId("apps").scrollTop = 0;
  if (report) updateRanking(report);
});
more.addEventListener("click", () => {
  const list = byId("apps");
  const firstNew = list.children.length;
  expanded = !expanded;
  list.scrollTop = 0;
  updateRanking(report);
  if (expanded && list.children[firstNew]) {
    const row = list.children[firstNew];
    if (list.scrollHeight > list.clientHeight) list.scrollTop = row.getBoundingClientRect().top - list.getBoundingClientRect().top;
    else row.scrollIntoView({ block: "nearest" });
    if (more.matches(":focus-visible")) row.querySelector("button").focus({ preventScroll: true });
  }
});
timelineToggle.addEventListener("click", () => {
  if (!detail) return openTimeline();
  resetTimeline();
  if (onDemand && report.timeline.length) report = { ...report, timelineDeferred: true, timeline: [] };
  updateTimeline(report);
});
const tools = byId("tools");
function dismissTools() {
  if (!tools.open) return;
  tools.open = false;
  tools.querySelector("summary").focus({ preventScroll: true });
}
tools.querySelector(".tools-panel").addEventListener("click", event => {
  if (event.target.closest("button")) dismissTools();
}, true);
document.addEventListener("pointerdown", event => {
  if (!tools.contains(event.target)) tools.open = false;
});
document.addEventListener("focusin", event => {
  if (!tools.contains(event.target)) tools.open = false;
});
document.addEventListener("keydown", event => {
  if (event.isComposing || document.querySelector("dialog[open]")) return;
  if (event.key === "Escape" && tools.open) dismissTools();
  if (event.ctrlKey && event.key.toLowerCase() === "f" && report?.apps?.length && !report.error) {
    event.preventDefault();
    search.focus();
    search.select();
  }
});
mode.addEventListener("change", () => {
  dismissTools();
  if (!report) return;
  byId("apps").scrollTop = 0;
  request(report.range, report.date);
});
periods.forEach(button => button.addEventListener("click", () => request(Number(button.dataset.range), report?.date)));
byId("previous").addEventListener("click", () => report && request(report.range, report.date, -1));
byId("next").addEventListener("click", () => report && request(report.range, report.date, 1));
byId("current").addEventListener("click", () => {
  if (report?.range === 3) request(3, shiftDay(report.today, 1 - report.trend.length), 0, false, false, report.today);
  else if (report) request(report.range);
});
byId("refresh").addEventListener("click", () => request(report?.range ?? 0, refreshDate(), 0, false, false, report?.end, true));
if (bridge) {
  bridge.addEventListener("message", receive);
  byId("mode-label").hidden = mode.hidden = legacyHost;
  if (live && !legacyHost) {
    pending = true;
    bridge.postMessage("resume");
  } else request(0);
  if (live) {
    const classic = byId("classic");
    classic.hidden = false;
    classic.addEventListener("click", () => bridge.postMessage("classic"));
    byId("tracking-status").hidden = false;
    byId("refresh").title = "刷新使用记录";
    const refreshLive = () => {
      const focusedChartButton = document.activeElement?.closest("#chart button, #calendar-days button");
      if (document.visibilityState === "visible" && !focusedChartButton &&
          !groupsDialog.open && !dates.open && !insight.open && !savingGroups)
        request(report?.range ?? 0, refreshDate(), 0, false, true);
    };
    window.setInterval(refreshLive, 5000);
    document.addEventListener("visibilitychange", refreshLive);
  }
} else {
  byId("report").setAttribute("aria-busy", "false");
  message("请在 AppUsagePreview.exe 中打开首页预览。");
}

