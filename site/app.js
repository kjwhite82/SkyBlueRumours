const LONDON = "Europe/London";
const elements = {
  themeToggle: document.querySelector("#theme-toggle"),
  lastUpdated: document.querySelector("#last-updated"),
  todayCount: document.querySelector("#today-count"),
  featuredHeadline: document.querySelector("#featured-headline"),
  featuredScore: document.querySelector("#featured-score"),
  featuredSource: document.querySelector("#featured-source"),
  staleWarning: document.querySelector("#stale-warning"),
  sampleNotice: document.querySelector("#sample-notice"),
  search: document.querySelector("#search-input"),
  type: document.querySelector("#type-filter"),
  date: document.querySelector("#date-filter"),
  sort: document.querySelector("#sort-select"),
  grid: document.querySelector("#rumour-grid"),
  status: document.querySelector("#load-status"),
  empty: document.querySelector("#empty-state"),
  resultCount: document.querySelector("#result-count"),
  clear: document.querySelector("#clear-filters")
};
let rumours = [];
let documentData = null;
const credibilityLabels = {
  confirmed: "Confirmed",
  reputableReport: "Reputable report",
  plausibleRumour: "Plausible rumour",
  weakRumour: "Weak rumour",
  pureGossip: "Pure gossip"
};
const typeLabels = {
  incoming: "Incoming",
  outgoing: "Outgoing",
  loanIn: "Loan in",
  loanOut: "Loan out",
  contract: "Contract",
  managerCoach: "Manager / coach",
  confirmedSigning: "Confirmed signing",
  confirmedDeparture: "Confirmed departure",
  other: "Other"
};
const credibilityRank = {
  confirmed: 5,
  reputableReport: 4,
  plausibleRumour: 3,
  weakRumour: 2,
  pureGossip: 1
};

function londonDate(value) {
  if (!value) return null;
  const parts = new Intl.DateTimeFormat("en-CA", {
    timeZone: LONDON,
    year: "numeric",
    month: "2-digit",
    day: "2-digit"
  }).formatToParts(new Date(value));
  const part = name => parts.find(item => item.type === name)?.value;
  return `${part("year")}-${part("month")}-${part("day")}`;
}

function dateValue(rumour) {
  return rumour.publishedAtUtc || rumour.firstSeenAtUtc;
}

function formatTime(value) {
  if (!value) return "Publication time unknown";
  return new Intl.DateTimeFormat("en-GB", {
    timeZone: LONDON,
    day: "numeric",
    month: "short",
    year: "numeric",
    hour: "2-digit",
    minute: "2-digit",
    timeZoneName: "short"
  }).format(new Date(value));
}

function setTheme(theme) {
  document.documentElement.dataset.theme = theme;
  elements.themeToggle.innerHTML = theme === "dark" ? "☀ <span>Theme</span>" : "☾ <span>Theme</span>";
  elements.themeToggle.setAttribute("aria-label", `Switch to ${theme === "dark" ? "light" : "dark"} mode`);
}

function initializeTheme() {
  let savedTheme = null;
  try {
    savedTheme = localStorage.getItem("sb-rumour-theme");
  } catch {
    savedTheme = null;
  }
  setTheme(savedTheme || (matchMedia("(prefers-color-scheme: dark)").matches ? "dark" : "light"));
  elements.themeToggle.addEventListener("click", () => {
    const next = document.documentElement.dataset.theme === "dark" ? "light" : "dark";
    setTheme(next);
    try {
      localStorage.setItem("sb-rumour-theme", next);
    } catch {
      // Theme still changes for this page view when storage is unavailable.
    }
  });
}

function isToday(value) {
  return londonDate(value) === londonDate(new Date().toISOString());
}

function renderOverview() {
  const today = rumours.filter(rumour => isToday(dateValue(rumour)));
  elements.todayCount.textContent = String(today.length);

  const updated = documentData?.lastUpdatedUtc;
  const attempted = documentData?.lastAttemptedAtUtc;
  elements.lastUpdated.textContent = updated
    ? `Updated ${formatTime(updated)} London time`
    : attempted
      ? `Last checked ${formatTime(attempted)} London time — no live collection yet`
      : "Update time not available";
  if (documentData?.isStaleData
    || updated && Date.now() - new Date(updated).getTime() > 90 * 60 * 1000) {
    elements.staleWarning.hidden = false;
    elements.staleWarning.textContent = documentData?.fallbackMessage
      || "The latest collection is overdue; showing the last saved stories.";
  } else {
    elements.staleWarning.hidden = true;
  }
  elements.sampleNotice.hidden = !documentData?.isSampleData;
  if (documentData?.isSampleData) {
    elements.sampleNotice.textContent = "The cards below are fictional examples, not current transfer reports.";
  }

  const top = [...today]
    .sort((a, b) => b.outrageousnessScore - a.outrageousnessScore)[0];
  if (!top) {
    elements.featuredHeadline.textContent = "No rumours have been found today.";
    elements.featuredScore.textContent = "— / 10";
    elements.featuredSource.textContent = "";
    return;
  }
  elements.featuredHeadline.textContent = top.headline;
  elements.featuredScore.textContent = `${top.outrageousnessScore} / 10`;
  elements.featuredSource.textContent = Array.isArray(top.sources) && top.sources.length
    ? [...new Set(top.sources.map(source => source.sourceName))].join(", ")
    : top.sourceName;
}

function matchesSearch(rumour, query) {
  if (!query) return true;
  const searchable = [
    rumour.headline,
    rumour.summary,
    rumour.playerName,
    rumour.currentClub,
    rumour.linkedClub,
    rumour.sourceName,
    ...(rumour.sources || []).map(source => source.sourceName),
    ...(rumour.tags || [])
  ].filter(Boolean).join(" ").toLocaleLowerCase();
  return searchable.includes(query);
}

function filteredRumours() {
  const query = elements.search.value.trim().toLocaleLowerCase();
  const type = elements.type.value;
  const period = elements.date.value;
  const now = Date.now();
  const week = 7 * 24 * 60 * 60 * 1000;

  return rumours.filter(rumour => {
    if (!matchesSearch(rumour, query)) return false;
    if (type === "incoming" && !["incoming", "loanIn", "confirmedSigning"].includes(rumour.type)) return false;
    if (type === "outgoing" && !["outgoing", "loanOut", "confirmedDeparture"].includes(rumour.type)) return false;
    if (type === "loans" && !["loanIn", "loanOut"].includes(rumour.type)) return false;
    if (type === "confirmed" && rumour.credibility !== "confirmed"
      && !["confirmedSigning", "confirmedDeparture"].includes(rumour.type)) return false;
    if (period === "today" && !isToday(dateValue(rumour))) return false;
    if (period === "week" && now - new Date(dateValue(rumour)).getTime() > week) return false;
    if (period === "archive" && now - new Date(dateValue(rumour)).getTime() <= week) return false;
    return true;
  });
}

function sortRumours(items) {
  const sort = elements.sort.value;
  return items.sort((a, b) => {
    if (sort === "oldest") return new Date(dateValue(a)) - new Date(dateValue(b));
    if (sort === "credibility") return (credibilityRank[b.credibility] || 0) - (credibilityRank[a.credibility] || 0)
      || new Date(dateValue(b)) - new Date(dateValue(a));
    if (sort === "outrageousness" || elements.type.value === "outrageous") {
      return b.outrageousnessScore - a.outrageousnessScore || new Date(dateValue(b)) - new Date(dateValue(a));
    }
    return new Date(dateValue(b)) - new Date(dateValue(a));
  });
}

function element(tag, className, text) {
  const node = document.createElement(tag);
  if (className) node.className = className;
  if (text) node.textContent = text;
  return node;
}

function createRumourCard(rumour) {
  const card = element("article", "rumour-card");
  const top = element("div", "card-top");
  top.append(element("span", "type-label", typeLabels[rumour.type] || "Other"));
  top.append(element(
    "span",
    documentData?.isSampleData ? "sample-card-label" : "unverified-label",
    documentData?.isSampleData ? "Fictional demo — not a real rumour" : "Unverified rumour"
  ));
  top.append(element("span", `credibility credibility-${rumour.credibility}`, credibilityLabels[rumour.credibility] || "Unverified"));
  card.append(top);
  card.append(element("h3", "", rumour.headline));
  if (rumour.summary) card.append(element("p", "card-summary", rumour.summary));

  const clubs = [rumour.playerName, rumour.currentClub, rumour.linkedClub].filter(Boolean);
  if (clubs.length) {
    const clubLine = element("div", "club-line");
    for (const club of clubs) clubLine.append(element("span", "club-tag", club));
    card.append(clubLine);
  }

  const bottom = element("div", "card-bottom");
  const outrageous = element("div", "outrage-line");
  outrageous.append(element("span", "outrage-caption", "Outrage"));
  const meter = element("span", "meter");
  meter.setAttribute("role", "meter");
  meter.setAttribute("aria-label", `Outrageousness ${rumour.outrageousnessScore} out of 10`);
  meter.setAttribute("aria-valuemin", "1");
  meter.setAttribute("aria-valuemax", "10");
  meter.setAttribute("aria-valuenow", String(rumour.outrageousnessScore));
  const fill = element("span");
  fill.style.width = `${Math.max(10, Math.min(100, rumour.outrageousnessScore * 10))}%`;
  meter.append(fill);
  outrageous.append(meter, element("span", "outrage-value", `${rumour.outrageousnessScore}/10`));
  bottom.append(outrageous);
  bottom.append(element("p", "outrage-explanation", rumour.outrageousnessExplanation));

  const sources = Array.isArray(rumour.sources) && rumour.sources.length
    ? rumour.sources
    : rumour.url
      ? [{ sourceName: rumour.sourceName, url: rumour.url, publishedAtUtc: rumour.publishedAtUtc }]
      : [];
  const sourceLinks = element("div", "source-links");
  for (const source of sources) {
    const row = element("div", "source-row");
    const name = element("strong", "", source.sourceName);
    const time = element("time", "", formatTime(source.publishedAtUtc));
    if (source.publishedAtUtc) time.dateTime = source.publishedAtUtc;
    const link = element("a", "story-link", "Read original ↗");
    link.href = source.url;
    link.target = "_blank";
    link.rel = "noopener noreferrer";
    link.setAttribute("aria-label", `Read original story at ${source.sourceName}: ${rumour.headline}`);
    row.append(name, time, link);
    sourceLinks.append(row);
  }
  if (sources.length === 0 && documentData?.isSampleData) {
    sourceLinks.append(element("p", "sample-source-note", "No original link — this is a fictional example."));
  }
  bottom.append(sourceLinks);
  card.append(bottom);
  return card;
}

function render() {
  const items = sortRumours(filteredRumours());
  elements.grid.replaceChildren(...items.map(createRumourCard));
  elements.resultCount.textContent = `${items.length} ${items.length === 1 ? "story" : "stories"}`;
  elements.empty.hidden = items.length > 0;
  elements.grid.hidden = items.length === 0;
  elements.status.hidden = true;
}

async function loadData() {
  try {
    const response = await fetch(new URL("data/rumours.json", document.baseURI), { cache: "no-cache" });
    if (!response.ok) throw new Error(`The data file returned HTTP ${response.status}.`);
    documentData = await response.json();
    if (!Array.isArray(documentData.rumours)) throw new Error("The data file is missing its rumours list.");
    rumours = documentData.rumours;
    renderOverview();
    render();
  } catch (error) {
    try {
      const response = await fetch(new URL("data/sample-rumours.json", document.baseURI), { cache: "no-cache" });
      if (!response.ok) throw new Error(`The sample fallback returned HTTP ${response.status}.`);
      documentData = await response.json();
      if (!Array.isArray(documentData.rumours)) throw new Error("The sample fallback is missing its rumours list.");
      documentData.isSampleData = true;
      documentData.isStaleData = true;
      documentData.fallbackMessage = `Live data could not be loaded (${error.message}); showing fictional examples instead.`;
      rumours = documentData.rumours;
      renderOverview();
      render();
    } catch (fallbackError) {
      elements.status.hidden = false;
      elements.status.textContent = `Rumours and sample fallback could not be loaded: ${error.message}; ${fallbackError.message}`;
      elements.status.setAttribute("role", "alert");
      elements.grid.hidden = true;
      elements.empty.hidden = true;
    }
  }
}

for (const control of [elements.search, elements.type, elements.date, elements.sort]) {
  control.addEventListener("input", render);
  control.addEventListener("change", render);
}
elements.clear.addEventListener("click", () => {
  elements.search.value = "";
  elements.type.value = "all";
  elements.date.value = "all";
  elements.sort.value = "newest";
  render();
});
document.addEventListener("keydown", event => {
  if (event.key === "/" && !["INPUT", "SELECT", "TEXTAREA"].includes(document.activeElement.tagName)) {
    event.preventDefault();
    elements.search.focus();
  }
});

initializeTheme();
loadData();
if ("serviceWorker" in navigator && location.protocol !== "file:") {
  window.addEventListener("load", () => navigator.serviceWorker.register("service-worker.js")
    .catch(error => console.warn("Offline app shell could not be registered.", error)));
}
