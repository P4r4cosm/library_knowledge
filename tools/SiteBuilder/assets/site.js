(function () {
  "use strict";

  const READ_KEY = "netkb_read_notes_v1";
  const rootPrefix = document.documentElement.dataset.rootPrefix || "";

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
        dot.textContent = isRead ? "[✓]" : "[ ]";
        dot.classList.toggle("is-read", isRead);
      }
    });

    const pill = document.getElementById("progress-pill");
    if (pill && total > 0) {
      pill.textContent = `Изучено: ${done}/${total}`;
    }

    const homeProg = document.getElementById("home-progress-text");
    if (homeProg && total > 0) {
      const pct = Math.round((done / total) * 100);
      homeProg.textContent = `${done} из ${total} статей (${pct}%)`;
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
      matches = searchIndex.slice(0, 12);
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
      searchResults.innerHTML = `<p style="padding:10px;font-family:monospace;color:#666;">Ничего не найдено по запросу "${escapeHtml(q)}".</p>`;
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

  // ---------------- Interactive Knowledge Graph (Obsidian-style Canvas 2D) ----------------
  function initGraph(canvas, graphData, options) {
    const ctx = canvas.getContext("2d");
    const isLocal = !!options.localNoteId;
    const readSet = getReadSet();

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

    let width = 300;
    let height = 220;
    let dpr = window.devicePixelRatio || 1;
    let scale = isLocal ? 1.0 : 0.92;
    let offsetX = 0;
    let offsetY = 0;

    function resize() {
      const rect = canvas.parentElement.getBoundingClientRect();
      width = Math.max(240, rect.width);
      height = Math.max(180, rect.height);
      canvas.width = Math.round(width * dpr);
      canvas.height = Math.round(height * dpr);
      ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
    }
    resize();
    window.addEventListener("resize", resize);

    // Deterministic radial-grouped initial layout so graph settles fast
    const sections = Array.from(enabledSections).sort();
    allNodes.forEach((n, i) => {
      if (isLocal && n.id === options.localNoteId) {
        n.x = 0;
        n.y = 0;
      } else {
        const sIdx = Math.max(0, sections.indexOf(n.section));
        const baseAngle = (sIdx / Math.max(1, sections.length)) * Math.PI * 2;
        const spread = (i % 7) * 0.25 - 0.7;
        const radius = isLocal ? 75 + (i % 3) * 18 : 130 + (i % 4) * 45;
        n.x = Math.cos(baseAngle + spread) * radius;
        n.y = Math.sin(baseAngle + spread) * radius;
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
        const r = nodeRadius(n) + 5;
        const dx = p.x - n.x;
        const dy = p.y - n.y;
        if (dx * dx + dy * dy <= r * r) return n;
      }
      return null;
    }

    function nodeRadius(n) {
      if (isLocal && n.id === options.localNoteId) return 9;
      return Math.min(11, 5 + Math.sqrt(n.degree || 1) * 1.3);
    }

    function stepPhysics() {
      const nodes = visibleNodes();
      const edges = visibleEdges();
      const repulse = isLocal ? 1800 : 3200;
      const springLen = isLocal ? 78 : 96;
      const springK = 0.025;
      const gravity = isLocal ? 0.015 : 0.008;

      for (let i = 0; i < nodes.length; i++) {
        const a = nodes[i];
        for (let j = i + 1; j < nodes.length; j++) {
          const b = nodes[j];
          let dx = a.x - b.x;
          let dy = a.y - b.y;
          let dist2 = dx * dx + dy * dy + 1;
          let force = repulse / dist2;
          let dist = Math.sqrt(dist2);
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
        n.vx += -n.x * gravity;
        n.vy += -n.y * gravity;
        n.vx *= 0.84;
        n.vy *= 0.84;
        n.x += Math.max(-14, Math.min(14, n.vx));
        n.y += Math.max(-14, Math.min(14, n.vy));
      }
    }

    function draw() {
      ctx.clearRect(0, 0, width, height);

      // Subtle classic graph-paper grid
      ctx.save();
      ctx.strokeStyle = "#f0efe7";
      ctx.lineWidth = 1;
      const grid = 28 * scale;
      if (grid >= 12) {
        const gx0 = ((width / 2 + offsetX) % grid + grid) % grid;
        const gy0 = ((height / 2 + offsetY) % grid + grid) % grid;
        ctx.beginPath();
        for (let x = gx0; x < width; x += grid) {
          ctx.moveTo(x, 0);
          ctx.lineTo(x, height);
        }
        for (let y = gy0; y < height; y += grid) {
          ctx.moveTo(0, y);
          ctx.lineTo(width, y);
        }
        ctx.stroke();
      }
      ctx.restore();

      ctx.save();
      ctx.translate(width / 2 + offsetX, height / 2 + offsetY);
      ctx.scale(scale, scale);

      const nodes = visibleNodes();
      const edges = visibleEdges();
      const active = hovered || selected;
      const activeNeighbors = new Set();
      if (active) {
        activeNeighbors.add(active.id);
        edges.forEach((e) => {
          if (e.source === active.id) activeNeighbors.add(e.target);
          if (e.target === active.id) activeNeighbors.add(e.source);
        });
      }

      // Edges
      for (const e of edges) {
        const a = nodeMap.get(e.source);
        const b = nodeMap.get(e.target);
        if (!a || !b) continue;
        const highlighted = active && (e.source === active.id || e.target === active.id);
        ctx.beginPath();
        ctx.moveTo(a.x, a.y);
        ctx.lineTo(b.x, b.y);
        ctx.strokeStyle = highlighted ? "#cc2200" : active ? "rgba(130,130,120,0.22)" : "rgba(105,105,95,0.45)";
        ctx.lineWidth = highlighted ? 1.8 : 1;
        ctx.stroke();
      }

      // Nodes
      for (const n of nodes) {
        const r = nodeRadius(n);
        const isFocus = active && n.id === active.id;
        const isDim = active && !activeNeighbors.has(n.id);
        const isCurrent = isLocal && n.id === options.localNoteId;
        const isRead = readSet.has(n.id);

        ctx.globalAlpha = isDim ? 0.25 : 1.0;

        if (isRead) {
          ctx.beginPath();
          ctx.arc(n.x, n.y, r + 3, 0, Math.PI * 2);
          ctx.strokeStyle = "#1b8a24";
          ctx.lineWidth = 2;
          ctx.stroke();
        }

        ctx.beginPath();
        ctx.arc(n.x, n.y, r, 0, Math.PI * 2);
        ctx.fillStyle = isCurrent ? "#cc0000" : n.color || "#1a355b";
        ctx.fill();
        ctx.strokeStyle = isFocus ? "#000000" : "#ffffff";
        ctx.lineWidth = isFocus ? 2.2 : 1.2;
        ctx.stroke();

        // Labels
        const showLabel = isLocal || scale >= 0.72 || isFocus || (active && activeNeighbors.has(n.id));
        if (showLabel) {
          ctx.font = (isFocus || isCurrent ? "bold " : "") + "11px Consolas, monospace";
          ctx.fillStyle = isFocus ? "#000000" : "#222220";
          ctx.textAlign = "center";
          ctx.fillText(n.shortTitle || n.title, n.x, n.y + r + 12);
        }
        ctx.globalAlpha = 1.0;
      }

      ctx.restore();
    }

    // Warmup physics so initial frame is readable
    for (let i = 0; i < 90; i++) stepPhysics();

    let frame = 0;
    function loop() {
      frame++;
      if (frame < 240 || dragged) {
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
        frame = Math.min(frame, 160);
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
        scale = Math.max(0.35, Math.min(2.6, scale * factor));
      },
      { passive: false }
    );

    // Inspector & controls for global graph
    const inspector = document.getElementById("graph-inspector");
    function showInspector(n) {
      if (!inspector) return;
      const isRead = readSet.has(n.id);
      inspector.innerHTML = `
        <div style="font-family:monospace;font-size:11px;color:#555;">[${escapeHtml(n.sectionTitle)}] ${isRead ? "✓ Изучено" : ""}</div>
        <div style="font-weight:bold;margin:3px 0 5px;">${escapeHtml(n.title)}</div>
        <div style="font-size:12px;color:#333;margin-bottom:7px;">${escapeHtml(n.summary || "")}</div>
        <div style="font-family:monospace;font-size:11px;margin-bottom:8px;">Связей: ${n.degree}</div>
        <a href="${rootPrefix}${n.url}" class="graph-btn" style="display:inline-block;text-decoration:none;color:#0033aa;font-weight:bold;">[ Открыть статью → ]</a>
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
      if (zoomIn) zoomIn.addEventListener("click", () => (scale = Math.min(2.6, scale * 1.2)));
      if (zoomOut) zoomOut.addEventListener("click", () => (scale = Math.max(0.35, scale / 1.2)));
      if (reset) {
        reset.addEventListener("click", () => {
          scale = 0.92;
          offsetX = 0;
          offsetY = 0;
          frame = 0;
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
            frame = 120;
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
