(function () {
  "use strict";

  const READ_KEY = "netkb_read_notes_v1";
  const THEME_KEY = "netkb_theme_v1";
  const rootPrefix = document.documentElement.dataset.rootPrefix || "";

  // ---------------- Theme Switcher (8 Classic & Eye-Searing Retro Themes) ----------------
  const VALID_THEMES = ["paper", "dark", "win95", "borland", "matrix", "amber", "geocities", "hotdog"];

  function getPreferredTheme() {
    try {
      let saved = localStorage.getItem(THEME_KEY);
      if (saved === "light") saved = "paper";
      if (VALID_THEMES.includes(saved)) return saved;
    } catch {}
    return window.matchMedia && window.matchMedia("(prefers-color-scheme: dark)").matches
      ? "dark"
      : "paper";
  }

  const themeListeners = [];

  function applyTheme(theme) {
    if (!VALID_THEMES.includes(theme)) theme = "paper";
    document.documentElement.dataset.theme = theme;
    try {
      localStorage.setItem(THEME_KEY, theme);
    } catch {}
    const sel = document.getElementById("theme-select");
    if (sel && sel.value !== theme) {
      sel.value = theme;
    }
    themeListeners.forEach((fn) => fn(theme));
  }

  applyTheme(getPreferredTheme());

  const themeSelect = document.getElementById("theme-select");
  if (themeSelect) {
    themeSelect.addEventListener("change", () => {
      applyTheme(themeSelect.value);
    });
  }

  // ---------------- Read Progress (localStorage) ----------------
  function getReadSet() {
    try {
      const raw = localStorage.getItem(READ_KEY);
      return new Set(raw ? JSON.parse(raw) : []);
    } catch {
      return new Set();
    }
  }

  function saveReadSet(set) {
    try {
      localStorage.setItem(READ_KEY, JSON.stringify(Array.from(set)));
    } catch {}
  }

  function syncReadUI() {
    const readSet = getReadSet();
    const noteLinks = document.querySelectorAll(".sidebar a[data-note-id]");
    let total = noteLinks.length;
    let done = 0;

    noteLinks.forEach((a) => {
      const id = a.dataset.noteId;
      const dot = a.querySelector(".nav-read-dot");
      const isRead = readSet.has(id);
      if (isRead) done++;
      if (dot) {
        dot.textContent = isRead ? "[x]" : "[ ]";
        dot.classList.toggle("is-read", isRead);
      }
    });

    const pill = document.getElementById("progress-pill");
    if (pill && total > 0) {
      pill.textContent = `Прочитано: ${done}/${total}`;
    }

    const homeProg = document.getElementById("home-progress-text");
    if (homeProg && total > 0) {
      const pct = Math.round((done / total) * 100);
      homeProg.textContent = `${done} из ${total} (${pct}%)`;
    }

    const chk = document.getElementById("note-read-checkbox");
    if (chk) {
      chk.checked = readSet.has(chk.dataset.noteId);
    }
  }

  const readCheckbox = document.getElementById("note-read-checkbox");
  if (readCheckbox) {
    readCheckbox.addEventListener("change", () => {
      const set = getReadSet();
      const id = readCheckbox.dataset.noteId;
      if (readCheckbox.checked) set.add(id);
      else set.delete(id);
      saveReadSet(set);
      syncReadUI();
    });
  }
  syncReadUI();

  // ---------------- Mobile Navigation Drawer ----------------
  const sidebar = document.getElementById("sidebar");
  const backdrop = document.getElementById("sidebar-backdrop");
  const menuBtn = document.getElementById("menu-toggle");
  const closeMenuBtn = document.getElementById("sidebar-close");

  function setMenu(open) {
    if (!sidebar || !backdrop) return;
    sidebar.classList.toggle("open", open);
    backdrop.classList.toggle("open", open);
  }

  if (menuBtn) menuBtn.addEventListener("click", () => setMenu(true));
  if (closeMenuBtn) closeMenuBtn.addEventListener("click", () => setMenu(false));
  if (backdrop) backdrop.addEventListener("click", () => setMenu(false));

  // ---------------- Syntax Highlighting & Copy Buttons ----------------
  if (window.hljs) {
    document.querySelectorAll(".code-block pre code").forEach((block) => {
      try {
        window.hljs.highlightElement(block);
      } catch {}
    });
  }

  document.querySelectorAll(".copy-btn").forEach((btn) => {
    btn.addEventListener("click", async () => {
      const wrapper = btn.closest(".code-block");
      const codeEl = wrapper && wrapper.querySelector("pre code");
      if (!codeEl) return;
      const text = codeEl.innerText;
      try {
        await navigator.clipboard.writeText(text);
      } catch {
        const ta = document.createElement("textarea");
        ta.value = text;
        ta.style.position = "fixed";
        ta.style.opacity = "0";
        document.body.appendChild(ta);
        ta.select();
        document.execCommand("copy");
        document.body.removeChild(ta);
      }
      const orig = btn.textContent;
      btn.textContent = "[ Скопировано! ]";
      btn.classList.add("copied");
      setTimeout(() => {
        btn.textContent = orig;
        btn.classList.remove("copied");
      }, 1600);
    });
  });

  // ---------------- Random Article Button ----------------
  const randomBtn = document.getElementById("random-note-btn");
  if (randomBtn) {
    randomBtn.addEventListener("click", () => {
      const links = Array.from(document.querySelectorAll(".sidebar a[data-note-id]"));
      if (!links.length) return;
      const current = document.body.dataset.noteId;
      const candidates = links.filter((a) => a.dataset.noteId !== current);
      const pick = (candidates.length ? candidates : links)[
        Math.floor(Math.random() * (candidates.length || links.length))
      ];
      window.location.href = pick.getAttribute("href");
    });
  }

  // ---------------- Instant Client-Side Search ----------------
  const searchModal = document.getElementById("search-modal");
  const searchInput = document.getElementById("search-input");
  const searchResults = document.getElementById("search-results");
  let searchIndex = null;

  async function loadSearchIndex() {
    if (searchIndex) return searchIndex;
    try {
      const res = await fetch(rootPrefix + "search-index.json");
      searchIndex = await res.json();
    } catch {
      searchIndex = [];
    }
    return searchIndex;
  }

  function openSearch() {
    if (!searchModal) return;
    searchModal.classList.add("open");
    loadSearchIndex().then(() => renderSearch(searchInput ? searchInput.value : ""));
    if (searchInput) {
      setTimeout(() => searchInput.focus(), 30);
    }
  }

  function closeSearch() {
    if (searchModal) searchModal.classList.remove("open");
  }

  function renderSearch(query) {
    if (!searchResults || !searchIndex) return;
    const q = (query || "").trim().toLowerCase();
    const terms = q.split(/\s+/).filter(Boolean);
    let matches;
    if (!terms.length) {
      matches = searchIndex.slice(0, 14);
    } else {
      matches = searchIndex
        .map((item) => {
          const titleL = item.title.toLowerCase();
          const tagsL = (item.tags || []).join(" ").toLowerCase();
          const bodyL = (item.text || "").toLowerCase();
          let score = 0;
          for (const t of terms) {
            if (titleL.includes(t)) score += 10;
            if (tagsL.includes(t)) score += 6;
            if (bodyL.includes(t)) score += 2;
          }
          return { item, score };
        })
        .filter((x) => x.score > 0)
        .sort((a, b) => b.score - a.score)
        .slice(0, 20)
        .map((x) => x.item);
    }

    if (!matches.length) {
      searchResults.innerHTML = `<p style="padding:10px;font-family:monospace;color:var(--text-muted);">Ничего не найдено по запросу "${escapeHtml(q)}".</p>`;
      return;
    }

    searchResults.innerHTML = matches
      .map(
        (m) => `
      <a class="search-hit" href="${rootPrefix}${m.url}">
        <div class="search-hit-title">${escapeHtml(m.title)}</div>
        <div class="search-hit-meta">[${escapeHtml(m.sectionTitle)}] ${(m.tags || []).map((t) => "#" + escapeHtml(t)).join(" ")}</div>
        <div class="search-hit-desc">${escapeHtml(m.summary || "")}</div>
      </a>`
      )
      .join("");
  }

  function escapeHtml(s) {
    return String(s)
      .replace(/&/g, "&amp;")
      .replace(/</g, "&lt;")
      .replace(/>/g, "&gt;")
      .replace(/"/g, "&quot;");
  }

  document.querySelectorAll("[data-open-search]").forEach((el) => {
    el.addEventListener("click", (e) => {
      e.preventDefault();
      setMenu(false);
      openSearch();
    });
  });

  const searchCloseBtn = document.getElementById("search-close");
  if (searchCloseBtn) searchCloseBtn.addEventListener("click", closeSearch);
  if (searchModal) {
    searchModal.addEventListener("click", (e) => {
      if (e.target === searchModal) closeSearch();
    });
  }
  if (searchInput) {
    searchInput.addEventListener("input", () => renderSearch(searchInput.value));
  }
  document.addEventListener("keydown", (e) => {
    if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === "k") {
      e.preventDefault();
      openSearch();
    } else if (e.key === "/" && document.activeElement.tagName !== "INPUT") {
      e.preventDefault();
      openSearch();
    } else if (e.key === "Escape") {
      closeSearch();
      setMenu(false);
    }
  });

  // ---------------- Interactive Knowledge Graph (Obsidian-style, Theme-Aware) ----------------
  function readGraphPalette() {
    const cs = getComputedStyle(document.documentElement);
    const get = (v, fb) => (cs.getPropertyValue(v) || "").trim() || fb;
    return {
      bg: get("--graph-bg", "#fafaf5"),
      dot: get("--graph-dot", "#dcdad0"),
      edge: get("--graph-edge", "rgba(95,95,88,0.34)"),
      edgeDim: get("--graph-edge-dim", "rgba(120,120,110,0.10)"),
      edgeActive: get("--graph-edge-active", "#c62828"),
      label: get("--graph-label", "#1c1c18"),
      labelBg: get("--graph-label-bg", "rgba(250,250,245,0.88)"),
      nodeStroke: get("--graph-node-stroke", "#ffffff"),
      nodeFocus: get("--graph-node-focus", "#111111"),
      readRing: get("--graph-read-ring", "#1b8a24"),
    };
  }

  function initGraph(canvas, graphData, options) {
    const ctx = canvas.getContext("2d");
    const isLocal = !!options.localNoteId;
    const readSet = getReadSet();
    let palette = readGraphPalette();

    themeListeners.push(() => {
      palette = readGraphPalette();
    });

    let allNodes = graphData.nodes.map((n) => ({ ...n }));
    let allEdges = graphData.edges.map((e) => ({ ...e }));

    if (isLocal) {
      const targetId = options.localNoteId;
      const neighborSet = new Set([targetId]);
      allEdges.forEach((e) => {
        if (e.source === targetId) neighborSet.add(e.target);
        if (e.target === targetId) neighborSet.add(e.source);
      });
      allNodes = allNodes.filter((n) => neighborSet.has(n.id));
      allEdges = allEdges.filter((e) => neighborSet.has(e.source) && neighborSet.has(e.target));
    }

    const enabledSections = new Set(allNodes.map((n) => n.section));
    let filterQuery = "";
    let showLabelsMode = "always"; // "always" | "hover"

    let width = 320;
    let height = 240;
    let dpr = window.devicePixelRatio || 1;
    let scale = 1.0;
    let offsetX = 0;
    let offsetY = 0;

    function resize() {
      const rect = canvas.parentElement.getBoundingClientRect();
      width = Math.max(240, rect.width);
      height = Math.max(190, rect.height);
      canvas.width = Math.round(width * dpr);
      canvas.height = Math.round(height * dpr);
      ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
    }
    resize();
    window.addEventListener("resize", resize);

    // Deterministic spacious clustered initial layout by section
    const sections = Array.from(enabledSections).sort();
    const sectionAnchors = new Map();
    sections.forEach((sec, idx) => {
      const angle = (idx / Math.max(1, sections.length)) * Math.PI * 2 - Math.PI / 2;
      const clusterRadius = isLocal ? 0 : 255;
      sectionAnchors.set(sec, {
        x: Math.cos(angle) * clusterRadius,
        y: Math.sin(angle) * clusterRadius,
      });
    });

    const sectionCounters = new Map();
    allNodes.forEach((n, i) => {
      if (isLocal && n.id === options.localNoteId) {
        n.x = 0;
        n.y = 0;
      } else if (isLocal) {
        const total = Math.max(1, allNodes.length - 1);
        const angle = (i / total) * Math.PI * 2;
        const r = 92 + (i % 2) * 24;
        n.x = Math.cos(angle) * r;
        n.y = Math.sin(angle) * r;
      } else {
        const anchor = sectionAnchors.get(n.section) || { x: 0, y: 0 };
        const count = sectionCounters.get(n.section) || 0;
        sectionCounters.set(n.section, count + 1);
        const localAngle = count * 2.39996; // golden angle spiral inside cluster
        const localR = 32 + Math.sqrt(count) * 34;
        n.x = anchor.x + Math.cos(localAngle) * localR;
        n.y = anchor.y + Math.sin(localAngle) * localR;
      }
      n.vx = 0;
      n.vy = 0;
    });

    const nodeMap = new Map(allNodes.map((n) => [n.id, n]));
    let hovered = null;
    let selected = null;
    let dragged = null;
    let panning = false;
    let panStart = { x: 0, y: 0 };
    let pointerMoved = false;

    function visibleNodes() {
      return allNodes.filter((n) => enabledSections.has(n.section));
    }

    function visibleEdges() {
      return allEdges.filter((e) => {
        const a = nodeMap.get(e.source);
        const b = nodeMap.get(e.target);
        return a && b && enabledSections.has(a.section) && enabledSections.has(b.section);
      });
    }

    function nodeRadius(n) {
      if (isLocal && n.id === options.localNoteId) return 9.5;
      return Math.min(11.5, 5.2 + Math.sqrt(n.degree || 1) * 1.45);
    }

    function toWorld(sx, sy) {
      return {
        x: (sx - width / 2 - offsetX) / scale,
        y: (sy - height / 2 - offsetY) / scale,
      };
    }

    function findNodeAt(sx, sy) {
      const p = toWorld(sx, sy);
      const nodes = visibleNodes();
      for (let i = nodes.length - 1; i >= 0; i--) {
        const n = nodes[i];
        const r = nodeRadius(n) + 7 / Math.max(0.5, scale);
        const dx = p.x - n.x;
        const dy = p.y - n.y;
        if (dx * dx + dy * dy <= r * r) return n;
      }
      return null;
    }

    function fitToView() {
      const nodes = visibleNodes();
      if (!nodes.length) return;
      let minX = Infinity, maxX = -Infinity, minY = Infinity, maxY = -Infinity;
      for (const n of nodes) {
        if (n.x < minX) minX = n.x;
        if (n.x > maxX) maxX = n.x;
        if (n.y < minY) minY = n.y;
        if (n.y > maxY) maxY = n.y;
      }
      const pad = isLocal ? 58 : 85;
      const spanX = Math.max(120, maxX - minX + pad * 2);
      const spanY = Math.max(120, maxY - minY + pad * 2);
      scale = Math.max(0.42, Math.min(1.35, Math.min(width / spanX, height / spanY)));
      const cx = (minX + maxX) / 2;
      const cy = (minY + maxY) / 2;
      offsetX = -cx * scale;
      offsetY = -cy * scale;
    }

    function stepPhysics() {
      const nodes = visibleNodes();
      const edges = visibleEdges();
      const repulse = isLocal ? 4200 : 11500;
      const springLen = isLocal ? 105 : 155;
      const springK = isLocal ? 0.028 : 0.014;
      const clusterK = isLocal ? 0 : 0.012;
      const gravity = isLocal ? 0.012 : 0.004;

      for (let i = 0; i < nodes.length; i++) {
        const a = nodes[i];
        for (let j = i + 1; j < nodes.length; j++) {
          const b = nodes[j];
          let dx = a.x - b.x;
          let dy = a.y - b.y;
          let dist2 = dx * dx + dy * dy + 16;
          let dist = Math.sqrt(dist2);
          let force = repulse / dist2;
          // Extra short-range spacing so labels don't pile up on top of each other
          const minSpace = isLocal ? 65 : 88;
          if (dist < minSpace) {
            force += (minSpace - dist) * 0.12;
          }
          let fx = (dx / dist) * force;
          let fy = (dy / dist) * force;
          a.vx += fx;
          a.vy += fy;
          b.vx -= fx;
          b.vy -= fy;
        }
      }

      for (const e of edges) {
        const a = nodeMap.get(e.source);
        const b = nodeMap.get(e.target);
        if (!a || !b) continue;
        const dx = b.x - a.x;
        const dy = b.y - a.y;
        const dist = Math.sqrt(dx * dx + dy * dy) || 1;
        const f = (dist - springLen) * springK;
        const fx = (dx / dist) * f;
        const fy = (dy / dist) * f;
        a.vx += fx;
        a.vy += fy;
        b.vx -= fx;
        b.vy -= fy;
      }

      for (const n of nodes) {
        if (n === dragged || (isLocal && n.id === options.localNoteId)) {
          n.vx = 0;
          n.vy = 0;
          continue;
        }
        // Gentle pull toward section cluster anchor keeps topics grouped like Obsidian
        const anchor = sectionAnchors.get(n.section);
        if (anchor && clusterK > 0) {
          n.vx += (anchor.x - n.x) * clusterK;
          n.vy += (anchor.y - n.y) * clusterK;
        }
        n.vx += -n.x * gravity;
        n.vy += -n.y * gravity;
        n.vx *= 0.80;
        n.vy *= 0.80;
        n.x += Math.max(-18, Math.min(18, n.vx));
        n.y += Math.max(-18, Math.min(18, n.vy));
      }
    }

    function draw() {
      ctx.fillStyle = palette.bg;
      ctx.fillRect(0, 0, width, height);

      // Subtle minimal dot backdrop (no loud grid lines!)
      const dotSpacing = 32 * scale;
      if (dotSpacing >= 14) {
        ctx.fillStyle = palette.dot;
        const gx0 = ((width / 2 + offsetX) % dotSpacing + dotSpacing) % dotSpacing;
        const gy0 = ((height / 2 + offsetY) % dotSpacing + dotSpacing) % dotSpacing;
        for (let x = gx0; x < width; x += dotSpacing) {
          for (let y = gy0; y < height; y += dotSpacing) {
            ctx.fillRect(Math.round(x), Math.round(y), 1.5, 1.5);
          }
        }
      }

      ctx.save();
      ctx.translate(width / 2 + offsetX, height / 2 + offsetY);
      ctx.scale(scale, scale);

      const nodes = visibleNodes();
      const edges = visibleEdges();
      const active = hovered || selected;
      const q = filterQuery.trim().toLowerCase();

      const activeNeighbors = new Set();
      if (active) {
        activeNeighbors.add(active.id);
        edges.forEach((e) => {
          if (e.source === active.id) activeNeighbors.add(e.target);
          if (e.target === active.id) activeNeighbors.add(e.source);
        });
      }

      const queryMatches = new Set();
      if (q) {
        nodes.forEach((n) => {
          if ((n.title + " " + (n.shortTitle || "") + " " + (n.sectionTitle || "")).toLowerCase().includes(q)) {
            queryMatches.add(n.id);
          }
        });
      }

      // 1. Edges
      for (const e of edges) {
        const a = nodeMap.get(e.source);
        const b = nodeMap.get(e.target);
        if (!a || !b) continue;
        const highlighted = active && (e.source === active.id || e.target === active.id);
        const dimmed = (active && !highlighted) || (q && !queryMatches.has(a.id) && !queryMatches.has(b.id));

        ctx.beginPath();
        ctx.moveTo(a.x, a.y);
        ctx.lineTo(b.x, b.y);
        ctx.strokeStyle = highlighted ? palette.edgeActive : dimmed ? palette.edgeDim : palette.edge;
        ctx.lineWidth = highlighted ? 2 / scale : 1 / Math.max(0.7, scale);
        ctx.stroke();
      }

      // 2. Nodes
      for (const n of nodes) {
        const r = nodeRadius(n);
        const isFocus = active && n.id === active.id;
        const isNeighbor = active && activeNeighbors.has(n.id);
        const isCurrent = isLocal && n.id === options.localNoteId;
        const isMatch = q && queryMatches.has(n.id);
        const isDim = (active && !isNeighbor) || (q && !isMatch && !isFocus);
        const isRead = readSet.has(n.id);

        ctx.globalAlpha = isDim ? 0.18 : 1.0;

        if (isRead) {
          ctx.beginPath();
          ctx.arc(n.x, n.y, r + 3.2, 0, Math.PI * 2);
          ctx.strokeStyle = palette.readRing;
          ctx.lineWidth = 2;
          ctx.stroke();
        }

        ctx.beginPath();
        ctx.arc(n.x, n.y, isFocus ? r + 1.5 : r, 0, Math.PI * 2);
        ctx.fillStyle = isCurrent ? "#d32f2f" : n.color || "#3b6eb5";
        ctx.fill();
        ctx.strokeStyle = isFocus || isMatch ? palette.nodeFocus : palette.nodeStroke;
        ctx.lineWidth = isFocus || isMatch ? 2.2 : 1.3;
        ctx.stroke();

        ctx.globalAlpha = 1.0;
      }

      // 3. Labels drawn in a separate pass ON TOP of all nodes & edges with clean readable pill!
      const fontSize = Math.max(9.5, Math.min(12.5, 11.5 / Math.sqrt(Math.max(0.55, scale))));
      ctx.textAlign = "center";
      ctx.textBaseline = "top";

      for (const n of nodes) {
        const isFocus = active && n.id === active.id;
        const isNeighbor = active && activeNeighbors.has(n.id);
        const isCurrent = isLocal && n.id === options.localNoteId;
        const isMatch = q && queryMatches.has(n.id);
        const isDim = (active && !isNeighbor) || (q && !isMatch && !isFocus);

        const shouldDraw =
          isFocus ||
          isNeighbor ||
          isCurrent ||
          isMatch ||
          (showLabelsMode === "always" && (isLocal || scale >= 0.38));

        if (!shouldDraw) continue;

        const r = nodeRadius(n);
        const text = n.shortTitle || n.title;
        ctx.font = `${isFocus || isCurrent || isMatch ? "bold " : ""}${fontSize.toFixed(1)}px Consolas, Verdana, sans-serif`;
        const metrics = ctx.measureText(text);
        const padX = 4;
        const padY = 2;
        const boxW = metrics.width + padX * 2;
        const boxH = fontSize + padY * 2;
        const ty = n.y + r + 5;

        ctx.globalAlpha = isDim ? 0.16 : 0.96;
        ctx.fillStyle = palette.labelBg;
        ctx.fillRect(n.x - boxW / 2, ty - padY, boxW, boxH);

        ctx.fillStyle = palette.label;
        ctx.fillText(text, n.x, ty);
        ctx.globalAlpha = 1.0;
      }

      ctx.restore();
    }

    // Settle layout cleanly before first render, then auto-fit viewport!
    for (let i = 0; i < 160; i++) stepPhysics();
    fitToView();

    let frame = 0;
    function loop() {
      frame++;
      if (frame < 120 || dragged) {
        stepPhysics();
      }
      draw();
      requestAnimationFrame(loop);
    }
    requestAnimationFrame(loop);

    function getPointerPos(e) {
      const rect = canvas.getBoundingClientRect();
      return { x: e.clientX - rect.left, y: e.clientY - rect.top };
    }

    canvas.addEventListener("pointerdown", (e) => {
      canvas.setPointerCapture(e.pointerId);
      const p = getPointerPos(e);
      const hit = findNodeAt(p.x, p.y);
      pointerMoved = false;
      if (hit) {
        dragged = hit;
      } else {
        panning = true;
        panStart = { x: p.x - offsetX, y: p.y - offsetY };
      }
    });

    canvas.addEventListener("pointermove", (e) => {
      const p = getPointerPos(e);
      if (dragged) {
        pointerMoved = true;
        const w = toWorld(p.x, p.y);
        dragged.x = w.x;
        dragged.y = w.y;
        frame = Math.min(frame, 80);
      } else if (panning) {
        pointerMoved = true;
        offsetX = p.x - panStart.x;
        offsetY = p.y - panStart.y;
      } else {
        hovered = findNodeAt(p.x, p.y);
        canvas.style.cursor = hovered ? "pointer" : "grab";
      }
    });

    canvas.addEventListener("pointerup", (e) => {
      const p = getPointerPos(e);
      const hit = findNodeAt(p.x, p.y);
      if (!pointerMoved && hit) {
        if (isLocal) {
          if (hit.id !== options.localNoteId) {
            window.location.href = rootPrefix + hit.url;
          }
        } else {
          if (selected && selected.id === hit.id) {
            window.location.href = rootPrefix + hit.url;
          } else {
            selected = hit;
            showInspector(hit);
          }
        }
      } else if (!pointerMoved && !hit && !isLocal) {
        selected = null;
        hideInspector();
      }
      dragged = null;
      panning = false;
    });

    canvas.addEventListener(
      "wheel",
      (e) => {
        e.preventDefault();
        const factor = e.deltaY < 0 ? 1.12 : 0.89;
        scale = Math.max(0.32, Math.min(2.6, scale * factor));
      },
      { passive: false }
    );

    const inspector = document.getElementById("graph-inspector");
    function showInspector(n) {
      if (!inspector) return;
      const isRead = readSet.has(n.id);
      inspector.innerHTML = `
        <div style="font-family:monospace;font-size:11px;color:var(--text-muted);">[${escapeHtml(n.sectionTitle)}] ${isRead ? "[x] Прочитано" : "[ ] Не прочитано"}</div>
        <div style="font-weight:bold;margin:3px 0 5px;">${escapeHtml(n.title)}</div>
        <div style="font-size:12px;color:var(--text-main);margin-bottom:7px;">${escapeHtml(n.summary || "")}</div>
        <div style="font-family:monospace;font-size:11px;margin-bottom:8px;color:var(--text-muted);">Связей: ${n.degree}</div>
        <a href="${rootPrefix}${n.url}" class="graph-btn" style="display:inline-block;text-decoration:none;font-weight:bold;">[ Открыть статью → ]</a>
      `;
      inspector.classList.add("visible");
    }
    function hideInspector() {
      if (inspector) inspector.classList.remove("visible");
    }

    if (!isLocal) {
      const zoomIn = document.getElementById("graph-zoom-in");
      const zoomOut = document.getElementById("graph-zoom-out");
      const reset = document.getElementById("graph-reset");
      const labelsToggle = document.getElementById("graph-labels-toggle");
      const filterInput = document.getElementById("graph-filter-input");

      if (zoomIn) zoomIn.addEventListener("click", () => (scale = Math.min(2.6, scale * 1.2)));
      if (zoomOut) zoomOut.addEventListener("click", () => (scale = Math.max(0.32, scale / 1.2)));
      if (reset) {
        reset.addEventListener("click", () => {
          fitToView();
        });
      }
      if (labelsToggle) {
        labelsToggle.addEventListener("click", () => {
          showLabelsMode = showLabelsMode === "always" ? "hover" : "always";
          labelsToggle.textContent = showLabelsMode === "always" ? "[ Подписи: вкл ]" : "[ Подписи: при наведении ]";
        });
      }
      if (filterInput) {
        filterInput.addEventListener("input", () => {
          filterQuery = filterInput.value;
        });
      }

      const legendEl = document.getElementById("graph-legend");
      if (legendEl) {
        const seen = new Map();
        allNodes.forEach((n) => {
          if (!seen.has(n.section)) seen.set(n.section, { title: n.sectionTitle, color: n.color });
        });
        legendEl.innerHTML = Array.from(seen.entries())
          .sort((a, b) => a[0].localeCompare(b[0]))
          .map(
            ([sec, info]) => `
            <label class="legend-item">
              <input type="checkbox" checked data-section="${escapeHtml(sec)}">
              <span class="legend-swatch" style="background:${info.color}"></span>
              <span>${escapeHtml(info.title)}</span>
            </label>`
          )
          .join("");

        legendEl.querySelectorAll("input[data-section]").forEach((cb) => {
          cb.addEventListener("change", () => {
            const s = cb.dataset.section;
            if (cb.checked) enabledSections.add(s);
            else enabledSections.delete(s);
            frame = 70;
          });
        });
      }
    }
  }

  const localCanvas = document.getElementById("local-graph-canvas");
  const globalCanvas = document.getElementById("global-graph-canvas");
  if (localCanvas || globalCanvas) {
    fetch(rootPrefix + "graph.json")
      .then((r) => r.json())
      .then((data) => {
        if (localCanvas) {
          initGraph(localCanvas, data, { localNoteId: localCanvas.dataset.noteId });
        }
        if (globalCanvas) {
          initGraph(globalCanvas, data, {});
        }
      })
      .catch(() => {});
  }
})();
