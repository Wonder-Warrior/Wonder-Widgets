/* ==========================================================================
   Wonder Widgets — Interactive Download & Live Desktop Workbench Engine
   Zero external dependencies. Pure vanilla ES2022 + Canvas2D + Web Audio API.
   ========================================================================== */

(() => {
  "use strict";

  const REPO = "Wonder-Warrior/Wonder-Widgets";
  const FALLBACK_URL = `https://github.com/${REPO}/releases/latest`;
  const REDUCED_MOTION = window.matchMedia("(prefers-reduced-motion: reduce)").matches;

  const state = {
    releaseTag: "v2.7.3",
    installerUrl: FALLBACK_URL,
    installerLabel: "Download Setup Installer (.exe)",
    portableUrl: FALLBACK_URL,
    portableLabel: "Portable Archive (.zip)",
    dlMode: "installer",
    tpMode: "active",
    mouseX: 0,
    mouseY: 0,
    pageVisible: !document.hidden,

    // Sandbox State
    widgets: {
      clock: true,
      lyrics: true,
      music: true,
      wallpaper: true,
      dock: true,
      toolbar: true
    },
    clockPreset: "lock",
    eqStyle: "mirrored",
    wpSpeed: 1.0,
    gameModeSim: false,
    playing: true,
    trackIdx: 0,
    trackSec: 4.2,
    audioOn: false
  };

  // =========================================================================
  // 1. UTILITY: TOAST & CLIPBOARD
  // =========================================================================
  let toastTimer = null;
  function showToast(msg) {
    const el = document.getElementById("toast");
    const txt = document.getElementById("toast-msg");
    if (!el || !txt) return;
    txt.textContent = msg;
    el.classList.add("show");
    clearTimeout(toastTimer);
    toastTimer = setTimeout(() => el.classList.remove("show"), 2600);
  }

  document.addEventListener("visibilitychange", () => {
    state.pageVisible = !document.hidden;
  });

  // =========================================================================
  // 2. PROCEDURAL TOPOGRAPHIC CONTOUR CANVAS (Background + Desktop Wallpaper)
  //    Marching-squares iso-contours over smooth layered sine-field terrain
  // =========================================================================
  function createTopoRenderer(canvas, opts) {
    const ctx = canvas.getContext("2d", { alpha: true });
    const cols = opts.cols || 44;
    const rows = opts.rows || 26;
    const stride = cols + 1;
    const field = new Float32Array((cols + 1) * (rows + 1));
    const hEdgeCount = (rows + 1) * cols;
    const vEdgeCount = rows * (cols + 1);
    const totalEdges = hEdgeCount + vEdgeCount;

    // Pre-allocated zero-GC buffers for polyline chaining & Bezier smoothing
    const ptX = new Float32Array(totalEdges);
    const ptY = new Float32Array(totalEdges);
    const adj0 = new Int32Array(totalEdges);
    const adj1 = new Int32Array(totalEdges);
    const visited = new Uint8Array(totalEdges);
    const activeEdges = new Int32Array(totalEdges);
    const chain = new Int32Array(totalEdges);

    let w = 0, h = 0, dpr = 1;

    function resize() {
      const rect = canvas.getBoundingClientRect();
      dpr = opts.dpr || Math.min(window.devicePixelRatio || 1, 1.5);
      w = Math.max(100, Math.floor(rect.width));
      h = Math.max(100, Math.floor(rect.height));
      canvas.width = Math.floor(w * dpr);
      canvas.height = Math.floor(h * dpr);
      ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
      ctx.lineCap = "round";
      ctx.lineJoin = "round";
    }
    resize();

    function evalField(nx, ny, t, mx, my, aspect) {
      let v =
        Math.sin(nx * 3.1 + t * 0.38) * Math.cos(ny * 2.7 - t * 0.29) * 0.56 +
        Math.sin((nx * 1.9 - ny * 2.2) + t * 0.24) * 0.34;

      if (opts.mouseReactive && mx >= 0 && my >= 0) {
        const dx = (nx - mx) * aspect;
        const dy = ny - my;
        const dist2 = dx * dx + dy * dy;
        const dist = Math.sqrt(dist2);
        // Smooth C-infinity water-drop meniscus lift + subtle concentric surface-tension ripple
        const dropLift = Math.exp(-dist2 * 24.0) * 0.72;
        const ripple = Math.cos(dist * 18.0 - t * 3.4) * Math.exp(-dist2 * 10.5) * 0.11;
        v += dropLift + ripple;
      }
      return v;
    }

    // Marching squares lookup for edge intersections (0:top, 1:right, 2:bottom, 3:left)
    const MS_TABLE = [
      [], [[3, 2]], [[2, 1]], [[3, 1]], [[0, 1]], [[3, 0], [2, 1]], [[0, 2]], [[3, 0]],
      [[0, 3]], [[0, 2]], [[0, 1], [3, 2]], [[0, 1]], [[1, 3]], [[1, 2]], [[2, 3]], []
    ];

    function linkEdge(a, b) {
      if (adj0[a] === -1) adj0[a] = b;
      else if (adj1[a] === -1) adj1[a] = b;
      if (adj0[b] === -1) adj0[b] = a;
      else if (adj1[b] === -1) adj1[b] = a;
    }

    const smX = new Float32Array(totalEdges);
    const smY = new Float32Array(totalEdges);

    function strokeSmoothChain(len, closed) {
      if (len < 2) return;
      if (len === 2) {
        ctx.moveTo(ptX[chain[0]], ptY[chain[0]]);
        ctx.lineTo(ptX[chain[1]], ptY[chain[1]]);
        return;
      }
      // 1-pass Laplacian relaxation removes any grid-cell kink or saddle corner
      for (let k = 0; k < len; k++) {
        if (!closed && (k === 0 || k === len - 1)) {
          smX[k] = ptX[chain[k]];
          smY[k] = ptY[chain[k]];
        } else {
          const prev = chain[(k - 1 + len) % len];
          const cur = chain[k];
          const nxt = chain[(k + 1) % len];
          smX[k] = 0.25 * ptX[prev] + 0.5 * ptX[cur] + 0.25 * ptX[nxt];
          smY[k] = 0.25 * ptY[prev] + 0.5 * ptY[cur] + 0.25 * ptY[nxt];
        }
      }

      if (closed) {
        ctx.moveTo((smX[len - 1] + smX[0]) * 0.5, (smY[len - 1] + smY[0]) * 0.5);
        for (let k = 0; k < len; k++) {
          const nk = (k + 1) % len;
          ctx.quadraticCurveTo(smX[k], smY[k], (smX[k] + smX[nk]) * 0.5, (smY[k] + smY[nk]) * 0.5);
        }
        ctx.closePath();
      } else {
        ctx.moveTo(smX[0], smY[0]);
        for (let k = 1; k < len - 1; k++) {
          ctx.quadraticCurveTo(smX[k], smY[k], (smX[k] + smX[k + 1]) * 0.5, (smY[k] + smY[k + 1]) * 0.5);
        }
        ctx.lineTo(smX[len - 1], smY[len - 1]);
      }
    }

    function draw(t, mxNorm = -1, myNorm = -1) {
      ctx.clearRect(0, 0, w, h);
      const cw = w / cols;
      const ch = h / rows;
      const aspect = w / Math.max(1, h);

      for (let j = 0; j <= rows; j++) {
        const ny = j / rows;
        const rowOff = j * stride;
        for (let i = 0; i <= cols; i++) {
          field[rowOff + i] = evalField(i / cols, ny, t, mxNorm, myNorm, aspect);
        }
      }

      const levels = opts.levels;
      for (let l = 0; l < levels.length; l++) {
        const iso = levels[l];
        const isAccent = Array.isArray(opts.accentIndices)
          ? opts.accentIndices.includes(l)
          : opts.accentIndex === l;
        ctx.lineWidth = isAccent ? (opts.accentLineWidth || opts.lineWidth || 1.5) : (opts.lineWidth || 1);
        ctx.strokeStyle = isAccent ? opts.accentStroke : opts.stroke;

        adj0.fill(-1);
        adj1.fill(-1);
        visited.fill(0);
        let activeCount = 0;

        for (let j = 0; j < rows; j++) {
          const r0 = j * stride;
          const r1 = (j + 1) * stride;
          const y0 = j * ch;
          const y1 = y0 + ch;

          for (let i = 0; i < cols; i++) {
            const v0 = field[r0 + i];
            const v1 = field[r0 + i + 1];
            const v2 = field[r1 + i + 1];
            const v3 = field[r1 + i];

            const idx =
              (v0 > iso ? 8 : 0) |
              (v1 > iso ? 4 : 0) |
              (v2 > iso ? 2 : 0) |
              (v3 > iso ? 1 : 0);

            const segs = MS_TABLE[idx];
            if (segs.length === 0) continue;

            const x0 = i * cw;
            const x1 = x0 + cw;

            const edgeIdAndPos = (e) => {
              let id;
              if (e === 0) {
                id = j * cols + i;
                if (adj0[id] === -1) {
                  const f = (iso - v0) / (v1 - v0 || 1e-6);
                  ptX[id] = x0 + f * cw;
                  ptY[id] = y0;
                  activeEdges[activeCount++] = id;
                }
              } else if (e === 1) {
                id = hEdgeCount + j * stride + (i + 1);
                if (adj0[id] === -1) {
                  const f = (iso - v1) / (v2 - v1 || 1e-6);
                  ptX[id] = x1;
                  ptY[id] = y0 + f * ch;
                  activeEdges[activeCount++] = id;
                }
              } else if (e === 2) {
                id = (j + 1) * cols + i;
                if (adj0[id] === -1) {
                  const f = (iso - v3) / (v2 - v3 || 1e-6);
                  ptX[id] = x0 + f * cw;
                  ptY[id] = y1;
                  activeEdges[activeCount++] = id;
                }
              } else {
                id = hEdgeCount + j * stride + i;
                if (adj0[id] === -1) {
                  const f = (iso - v0) / (v3 - v0 || 1e-6);
                  ptX[id] = x0;
                  ptY[id] = y0 + f * ch;
                  activeEdges[activeCount++] = id;
                }
              }
              return id;
            };

            for (let s = 0; s < segs.length; s++) {
              const idA = edgeIdAndPos(segs[s][0]);
              const idB = edgeIdAndPos(segs[s][1]);
              linkEdge(idA, idB);
            }
          }
        }

        ctx.beginPath();
        // Pass 1: open polylines (starting from degree-1 boundary endpoints)
        for (let a = 0; a < activeCount; a++) {
          const start = activeEdges[a];
          if (visited[start] || adj1[start] !== -1 || adj0[start] === -1) continue;
          let len = 0;
          let prev = -1;
          let cur = start;
          while (cur !== -1 && !visited[cur]) {
            visited[cur] = 1;
            chain[len++] = cur;
            const n0 = adj0[cur];
            const n1 = adj1[cur];
            const nxt = n0 !== prev ? n0 : n1;
            prev = cur;
            cur = nxt;
          }
          strokeSmoothChain(len, false);
        }

        // Pass 2: closed contour loops
        for (let a = 0; a < activeCount; a++) {
          const start = activeEdges[a];
          if (visited[start] || adj0[start] === -1) continue;
          let len = 0;
          let prev = -1;
          let cur = start;
          while (cur !== -1 && !visited[cur]) {
            visited[cur] = 1;
            chain[len++] = cur;
            const n0 = adj0[cur];
            const n1 = adj1[cur];
            const nxt = n0 !== prev ? n0 : n1;
            prev = cur;
            cur = nxt;
          }
          strokeSmoothChain(len, true);
        }
        ctx.stroke();
      }
    }

    return { resize, draw };
  }

  const bgTopoCanvas = document.getElementById("topo-bg");
  const bgTopo = bgTopoCanvas
    ? createTopoRenderer(bgTopoCanvas, {
        cols: 44,
        rows: 26,
        dpr: 1,
        levels: [-0.62, -0.40, -0.18, 0.04, 0.26, 0.48, 0.68],
        stroke: "rgba(240, 245, 235, 0.14)",
        accentStroke: "rgba(180, 240, 48, 0.34)",
        accentIndices: [2, 5],
        lineWidth: 1.35,
        accentLineWidth: 1.85,
        mouseReactive: true
      })
    : null;

  const wpCanvas = document.getElementById("desktop-wallpaper-canvas");
  const wpTopo = wpCanvas
    ? createTopoRenderer(wpCanvas, {
        cols: 40,
        rows: 24,
        levels: [-0.65, -0.40, -0.15, 0.10, 0.35, 0.58],
        stroke: "rgba(240, 245, 235, 0.18)",
        accentStroke: "rgba(180, 240, 48, 0.34)",
        accentIndex: 4,
        lineWidth: 1.3,
        accentLineWidth: 1.7,
        mouseReactive: false
      })
    : null;

  window.addEventListener("resize", () => {
    bgTopo?.resize();
    wpTopo?.resize();
    resizeLyricsCanvas();
    resizeEqCanvas();
  });

  if (typeof ResizeObserver !== "undefined") {
    const ro = new ResizeObserver(() => {
      wpTopo?.resize();
      resizeLyricsCanvas();
      resizeEqCanvas();
    });
    const frameEl = document.getElementById("desktop-frame");
    if (frameEl) ro.observe(frameEl);
  }

  // Mechanical glyph-decode intro on accent headline word (zero layout jitter)
  const decodeEl = document.getElementById("hero-decode");
  if (decodeEl && !REDUCED_MOTION) {
    const targetText = decodeEl.dataset.decode || decodeEl.textContent || "machined";
    const glyphs = "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789/#_";
    const startTs = performance.now();
    const totalMs = 440;
    const stepDecode = (ts) => {
      const p = Math.min(1, (ts - startTs) / totalMs);
      const locked = Math.floor(p * targetText.length);
      let out = "";
      for (let i = 0; i < targetText.length; i++) {
        out += i < locked ? targetText[i] : glyphs[(i * 7 + Math.floor(ts / 28)) % glyphs.length];
      }
      decodeEl.textContent = p >= 1 ? targetText : out;
      if (p < 1) requestAnimationFrame(stepDecode);
    };
    requestAnimationFrame(stepDecode);
  }

  // =========================================================================
  // 3. TOP BAR HUD, SCROLL PROGRESS, ACTIVE NAV & REVEALS
  // =========================================================================
  const hudCoords = document.getElementById("hud-coords");
  const hudScroll = document.getElementById("hud-scroll");
  const scrollBar = document.getElementById("scroll-progress");

  window.addEventListener("pointermove", (e) => {
    state.mouseX = e.clientX;
    state.mouseY = e.clientY;
    if (hudCoords) {
      const x = String(Math.round(e.clientX)).padStart(4, "0");
      const y = String(Math.round(e.clientY)).padStart(4, "0");
      hudCoords.textContent = `X:${x} Y:${y}`;
    }
  }, { passive: true });

  function updateScrollHud() {
    const max = Math.max(1, document.documentElement.scrollHeight - window.innerHeight);
    const pct = Math.min(100, Math.max(0, Math.round((window.scrollY / max) * 100)));
    if (scrollBar) scrollBar.style.width = `${pct}%`;
    if (hudScroll) hudScroll.textContent = `${String(pct).padStart(2, "0")}%`;
  }
  window.addEventListener("scroll", updateScrollHud, { passive: true });
  updateScrollHud();

  // Section reveals + benchmark bar animation
  const revealObserver = new IntersectionObserver(
    (entries) => {
      entries.forEach((entry) => {
        if (!entry.isIntersecting) return;
        entry.target.classList.add("in");
        if (entry.target.id === "architecture") {
          document.querySelectorAll("#bench-bars .bar-fill[data-bar]").forEach((bar) => {
            bar.style.width = `${bar.dataset.bar}%`;
          });
        }
      });
    },
    { threshold: 0.12 }
  );
  document.querySelectorAll(".reveal").forEach((el) => revealObserver.observe(el));

  // Active nav highlight
  const navLinks = Array.from(document.querySelectorAll(".nav-links a[data-section]"));
  const navObserver = new IntersectionObserver(
    (entries) => {
      entries.forEach((entry) => {
        if (entry.isIntersecting) {
          navLinks.forEach((a) => a.classList.toggle("active", a.dataset.section === entry.target.id));
        }
      });
    },
    { rootMargin: "-35% 0px -50% 0px" }
  );
  ["workbench", "modules", "architecture", "releases"].forEach((id) => {
    const el = document.getElementById(id);
    if (el) navObserver.observe(el);
  });

  // =========================================================================
  // 4. DOWNLOAD CONSOLE & LIVE GITHUB RELEASES API
  // =========================================================================
  const btnPrimaryDl = document.getElementById("btn-primary-dl");
  const btnSecondaryDl = document.getElementById("btn-secondary-dl");
  const dcCtaRow = document.getElementById("dc-cta-row");
  const dcCliBox = document.getElementById("dc-cli-box");
  const dcCliText = document.getElementById("dc-cli-text");

  function syncDownloadConsole() {
    document.querySelectorAll("[data-dl-mode]").forEach((b) => {
      b.classList.toggle("active", b.dataset.dlMode === state.dlMode);
    });
    if (state.dlMode === "cli") {
      dcCliBox?.classList.add("visible");
    } else {
      dcCliBox?.classList.remove("visible");
    }

    if (btnPrimaryDl && btnSecondaryDl) {
      if (state.dlMode === "portable") {
        btnPrimaryDl.href = state.portableUrl;
        btnPrimaryDl.textContent = state.portableLabel;
        btnSecondaryDl.href = state.installerUrl;
        btnSecondaryDl.textContent = state.installerLabel;
      } else {
        btnPrimaryDl.href = state.installerUrl;
        btnPrimaryDl.textContent = state.installerLabel;
        btnSecondaryDl.href = state.portableUrl;
        btnSecondaryDl.textContent = state.portableLabel;
      }
    }
    if (dcCliText) {
      const exeUrl = state.installerUrl !== FALLBACK_URL
        ? state.installerUrl
        : `https://github.com/${REPO}/releases/latest/download/WonderWidgets-Setup-${state.releaseTag.replace(/^v/i, "")}.exe`;
      dcCliText.textContent = `iwr "${exeUrl}" -OutFile "$env:TEMP\\WonderWidgets-Setup.exe"; & "$env:TEMP\\WonderWidgets-Setup.exe"`;
    }
  }

  document.querySelectorAll("[data-dl-mode]").forEach((btn) => {
    btn.addEventListener("click", () => {
      state.dlMode = btn.dataset.dlMode;
      syncDownloadConsole();
    });
  });

  document.getElementById("btn-copy-cli")?.addEventListener("click", async () => {
    try {
      await navigator.clipboard.writeText(dcCliText.textContent);
      showToast("PowerShell command copied to clipboard");
    } catch {
      showToast("Select and copy the PowerShell line");
    }
  });

  async function loadLatestRelease() {
    try {
      const res = await fetch(`https://api.github.com/repos/${REPO}/releases/latest`);
      if (!res.ok) throw new Error("GitHub API unavailable");
      const rel = await res.json();
      const tag = rel.tag_name || "v2.7.3";
      state.releaseTag = tag;

      const navVer = document.getElementById("nav-ver");
      const verBadge = document.getElementById("ver-badge");
      if (navVer) navVer.textContent = tag.toUpperCase();
      if (verBadge) verBadge.textContent = `RELEASE ${tag.toUpperCase()}`;

      const assets = Array.isArray(rel.assets) ? rel.assets : [];
      const exe = assets.find((a) => a.name && a.name.toLowerCase().endsWith(".exe"));
      const zip = assets.find((a) => a.name && a.name.toLowerCase().endsWith(".zip"));

      if (exe?.browser_download_url) {
        const mb = (exe.size / (1024 * 1024)).toFixed(1);
        state.installerUrl = exe.browser_download_url;
        state.installerLabel = `Download Installer (${tag} · ${mb} MB)`;
      }
      if (zip?.browser_download_url) {
        const mb = (zip.size / (1024 * 1024)).toFixed(1);
        state.portableUrl = zip.browser_download_url;
        state.portableLabel = `Portable ZIP (${mb} MB)`;
      }

      const totalDownloads = assets.reduce((sum, a) => sum + (a.download_count || 0), 0);
      const dlMeta = document.getElementById("dl-count-meta");
      if (dlMeta && totalDownloads > 0) {
        dlMeta.textContent = `${totalDownloads.toLocaleString()} RELEASE DOWNLOADS`;
      }

      if (rel.published_at) {
        const dt = new Date(rel.published_at).toLocaleDateString(undefined, {
          year: "numeric",
          month: "short",
          day: "numeric"
        }).toUpperCase();
        const relTag = document.getElementById("release-date-tag");
        if (relTag) relTag.textContent = `${tag.toUpperCase()} · ${dt}`;
      }

      const relTitle = document.getElementById("release-title");
      const relNotes = document.getElementById("release-notes");
      if (relTitle) relTitle.textContent = `Release ${tag}`;
      if (relNotes) {
        relNotes.textContent = rel.body && rel.body.trim().length > 0
          ? rel.body.trim()
          : `Wonder Widgets ${tag} — Native Win32 modular desktop widgets release.`;
      }

      const assetList = document.getElementById("asset-list");
      if (assetList && assets.length > 0) {
        assetList.innerHTML = "";
        assets.forEach((a) => {
          const mb = (a.size / (1024 * 1024)).toFixed(1);
          const isExe = a.name.toLowerCase().endsWith(".exe");
          const row = document.createElement("div");
          row.className = "asset-row";
          row.innerHTML = `
            <div>
              <div class="asset-name">${escapeHtml(a.name)}</div>
              <div class="asset-meta pm-micro">${mb} MB · ${(a.download_count || 0).toLocaleString()} DOWNLOADS</div>
            </div>
            <a class="btn btn-sm ${isExe ? "btn-primary" : "btn-secondary"}" href="${escapeHtml(a.browser_download_url)}">Download</a>
          `;
          assetList.appendChild(row);
        });
      }

      syncDownloadConsole();
    } catch {
      const relNotes = document.getElementById("release-notes");
      if (relNotes) {
        relNotes.textContent =
          "• Precision Matte (Lime & Obsidian) UI redesign across Host & Installer\n" +
          "• Verbatim Rainmeter (.rmskin / .ini) clock preset importer\n" +
          "• Upgraded 2-row constellation Sky Lyrics with smooth firefly flow\n" +
          "• Desktop occlusion sleep (0.0% CPU / 0% GPU behind maximized apps)\n" +
          "• Windows 11 24H2+ DXVA Live Wallpaper + Home & Lock Screen first-frame sync";
      }
      syncDownloadConsole();
    }
  }

  function escapeHtml(s) {
    return String(s).replace(/[&<>"']/g, (c) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c]));
  }

  loadLatestRelease();

  // =========================================================================
  // 5. LIVE TELEMETRY SPARKLINES (1:1 WonderSparkGraph Parity)
  // =========================================================================
  const ramSamples = new Array(36).fill(59);
  const cpuSamples = new Array(36).fill(0.4);
  const ramCanvas = document.getElementById("spark-ram");
  const cpuCanvas = document.getElementById("spark-cpu");
  const ramValEl = document.getElementById("tp-ram-val");
  const cpuValEl = document.getElementById("tp-cpu-val");
  const tpDot = document.getElementById("tp-dot");
  const tpLabel = document.getElementById("tp-state-label");

  function drawSparkline(canvas, samples, maxVal) {
    if (!canvas) return;
    const ctx = canvas.getContext("2d");
    const w = canvas.width;
    const h = canvas.height;
    ctx.clearRect(0, 0, w, h);

    // Subtle 2-line matte grid
    ctx.strokeStyle = "rgba(240, 245, 235, 0.06)";
    ctx.lineWidth = 1;
    ctx.beginPath();
    ctx.moveTo(0, h * 0.33);
    ctx.lineTo(w, h * 0.33);
    ctx.moveTo(0, h * 0.66);
    ctx.lineTo(w, h * 0.66);
    ctx.stroke();

    const step = w / (samples.length - 1);
    ctx.beginPath();
    for (let i = 0; i < samples.length; i++) {
      const x = i * step;
      const norm = Math.min(1, Math.max(0, samples[i] / maxVal));
      const y = h - 4 - norm * (h - 10);
      if (i === 0) ctx.moveTo(x, y);
      else ctx.lineTo(x, y);
    }

    // Flat lime tint fill under line (no gradient, strict Precision Matte)
    ctx.lineTo(w, h);
    ctx.lineTo(0, h);
    ctx.closePath();
    ctx.fillStyle = "rgba(180, 240, 48, 0.11)";
    ctx.fill();

    // Crisp 1.5px Signal Lime polyline
    ctx.beginPath();
    for (let i = 0; i < samples.length; i++) {
      const x = i * step;
      const norm = Math.min(1, Math.max(0, samples[i] / maxVal));
      const y = h - 4 - norm * (h - 10);
      if (i === 0) ctx.moveTo(x, y);
      else ctx.lineTo(x, y);
    }
    ctx.strokeStyle = "#B4F030";
    ctx.lineWidth = 1.5;
    ctx.stroke();
  }

  function setTelemetryMode(mode) {
    state.tpMode = mode;
    document.querySelectorAll("[data-tp-mode]").forEach((b) => {
      b.classList.toggle("active", b.dataset.tpMode === mode);
    });
    if (tpDot) tpDot.classList.toggle("paused", mode === "occluded");
    if (tpLabel) tpLabel.textContent = mode === "occluded" ? "OCCLUDED SLEEP" : "ACTIVE DESKTOP";
  }

  document.querySelectorAll("[data-tp-mode]").forEach((btn) => {
    btn.addEventListener("click", () => setTelemetryMode(btn.dataset.tpMode));
  });

  setInterval(() => {
    if (!state.pageVisible) return;
    const isOccluded = state.tpMode === "occluded" || state.gameModeSim;
    const targetRam = isOccluded ? 26.4 + (Math.random() - 0.5) * 0.6 : 58.5 + (Math.random() - 0.5) * 1.4;
    const targetCpu = isOccluded ? 0.0 : (state.playing ? 0.35 + Math.random() * 0.35 : 0.05 + Math.random() * 0.05);

    const prevRam = ramSamples[ramSamples.length - 1];
    const prevCpu = cpuSamples[cpuSamples.length - 1];
    const nextRam = prevRam + (targetRam - prevRam) * 0.28;
    const nextCpu = prevCpu + (targetCpu - prevCpu) * 0.35;

    ramSamples.push(nextRam);
    ramSamples.shift();
    cpuSamples.push(nextCpu);
    cpuSamples.shift();

    drawSparkline(ramCanvas, ramSamples, 100);
    drawSparkline(cpuCanvas, cpuSamples, 5.0);

    if (ramValEl) ramValEl.textContent = `${nextRam.toFixed(1)} MB`;
    if (cpuValEl) cpuValEl.textContent = `${nextCpu < 0.03 ? "0.0" : nextCpu.toFixed(1)}%`;

    const tbCpu = document.getElementById("sim-tb-cpu");
    const tbRam = document.getElementById("sim-tb-ram");
    if (tbCpu) tbCpu.textContent = `CPU ${nextCpu < 0.03 ? "0.0" : nextCpu.toFixed(1)}%`;
    if (tbRam) tbRam.textContent = `RAM ${Math.round(nextRam)} MB`;
  }, 650);

  // =========================================================================
  // 6. INTERACTIVE DESKTOP SANDBOX: CLOCK, SKY LYRICS, WEB AUDIO EQ, DOCK
  // =========================================================================
  const clockTarget = document.getElementById("clock-render-target");
  const clockModeBadge = document.getElementById("clock-mode-badge");
  const simTbClock = document.getElementById("sim-tb-clock");

  function renderSimulatedClock() {
    const now = new Date();
    const h24 = now.getHours();
    const h12 = h24 % 12 || 12;
    const mm = String(now.getMinutes()).padStart(2, "0");
    const ss = String(now.getSeconds()).padStart(2, "0");
    const ampm = h24 >= 12 ? "PM" : "AM";
    const dayFull = now.toLocaleDateString("en-US", { weekday: "long" });
    const dayShort = now.toLocaleDateString("en-US", { weekday: "short" }).toUpperCase();
    const monthFull = now.toLocaleDateString("en-US", { month: "long" });
    const dateNum = now.getDate();
    const year = now.getFullYear();

    if (simTbClock) simTbClock.textContent = `${String(h24).padStart(2, "0")}:${mm}`;
    if (!clockTarget) return;

    if (state.clockPreset === "lock") {
      if (clockModeBadge) clockModeBadge.textContent = "NATIVE PRESET";
      clockTarget.innerHTML = `
        <div class="clock-lock-time">${h12}:${mm}</div>
        <div class="clock-lock-date">${dayFull}, ${monthFull} ${dateNum}</div>
      `;
    } else if (state.clockPreset === "mond") {
      if (clockModeBadge) clockModeBadge.textContent = "NATIVE PRESET";
      clockTarget.innerHTML = `
        <div class="clock-mond-day">${dayFull}</div>
        <div class="clock-mond-date">${dateNum} ${monthFull}, ${year}</div>
        <div class="clock-mond-time">- ${h12}:${mm} ${ampm} -</div>
      `;
    } else {
      if (clockModeBadge) clockModeBadge.textContent = "NATIVE PRESET";
      clockTarget.innerHTML = `
        <div class="clock-amber">
          <div class="clock-amber-time">[ ${String(h24).padStart(2, "0")}:${mm}:${ss} ]</div>
          <div class="clock-amber-meta">${dayFull.toUpperCase()} · ${year}-${String(now.getMonth() + 1).padStart(2, "0")}-${String(dateNum).padStart(2, "0")}</div>
        </div>
      `;
    }
  }
  renderSimulatedClock();
  setInterval(renderSimulatedClock, 1000);

  document.querySelectorAll("[data-clock-preset]").forEach((btn) => {
    btn.addEventListener("click", () => {
      state.clockPreset = btn.dataset.clockPreset;
      document.querySelectorAll("[data-clock-preset]").forEach((b) => b.classList.toggle("active", b === btn));
      renderSimulatedClock();
    });
  });

  // --- Sample Tracks + Sky Lyrics Constellation Engine ---
  const TRACKS = [
    {
      title: "Midnight Telemetry",
      artist: "Signal Lime Orchestra",
      duration: 138,
      lines: [
        { t: 0.0, focus: 3, words: ["Drifting", "past", "the", "quiet", "horizon"] },
        { t: 4.0, focus: 2, words: ["Signals", "glow", "across", "the", "obsidian", "sky"] },
        { t: 8.5, focus: 4, words: ["Every", "frame", "moves", "without", "weight", "or", "noise"] },
        { t: 13.0, focus: 1, words: ["Zero", "clutter", "just", "rhythm", "and", "light"] }
      ]
    },
    {
      title: "Topographic Drift",
      artist: "Matte Architecture",
      duration: 164,
      lines: [
        { t: 0.0, focus: 2, words: ["Contours", "bending", "under", "still", "glass"] },
        { t: 4.2, focus: 3, words: ["Tracing", "every", "pulse", "into", "silence"] },
        { t: 8.4, focus: 2, words: ["Locked", "in", "sync", "with", "the", "night"] }
      ]
    },
    {
      title: "Constellation Loop",
      artist: "Native Win32",
      duration: 122,
      lines: [
        { t: 0.0, focus: 1, words: ["Starlight", "floating", "word", "by", "word"] },
        { t: 4.0, focus: 3, words: ["Soft", "fireflies", "find", "the", "melody"] },
        { t: 8.2, focus: 2, words: ["Paused", "the", "moment", "you", "enter", "the", "game"] }
      ]
    }
  ];

  const lyricsCanvas = document.getElementById("sky-lyrics-canvas");
  const lyricsCtx = lyricsCanvas ? lyricsCanvas.getContext("2d") : null;
  let lyrW = 520, lyrH = 158;
  let moteX = 260, moteY = 78;

  function resizeLyricsCanvas() {
    if (!lyricsCanvas || !lyricsCtx) return;
    const r = lyricsCanvas.getBoundingClientRect();
    const dpr = Math.min(window.devicePixelRatio || 1, 2);
    lyrW = Math.max(200, Math.floor(r.width));
    lyrH = Math.max(110, Math.floor(r.height));
    lyricsCanvas.width = Math.floor(lyrW * dpr);
    lyricsCanvas.height = Math.floor(lyrH * dpr);
    lyricsCtx.setTransform(dpr, 0, 0, dpr, 0, 0);
  }
  resizeLyricsCanvas();

  function drawFourStar(ctx, cx, cy, r, col) {
    const inner = r * 0.25;
    ctx.fillStyle = col;
    ctx.beginPath();
    ctx.moveTo(cx, cy - r);
    ctx.lineTo(cx + inner, cy - inner);
    ctx.lineTo(cx + r, cy);
    ctx.lineTo(cx + inner, cy + inner);
    ctx.lineTo(cx, cy + r);
    ctx.lineTo(cx - inner, cy + inner);
    ctx.lineTo(cx - r, cy);
    ctx.lineTo(cx - inner, cy - inner);
    ctx.closePath();
    ctx.fill();
  }

  function renderSkyLyrics(timeSec, dt) {
    if (!lyricsCtx || !state.widgets.lyrics) return;
    lyricsCtx.clearRect(0, 0, lyrW, lyrH);

    const track = TRACKS[state.trackIdx];
    const loopDur = track.lines[track.lines.length - 1].t + 4.4;
    const pos = state.trackSec % loopDur;

    let activeLineIdx = 0;
    for (let i = 0; i < track.lines.length; i++) {
      if (pos >= track.lines[i].t) activeLineIdx = i;
    }

    const line = track.lines[activeLineIdx];
    const nextStart = activeLineIdx + 1 < track.lines.length ? track.lines[activeLineIdx + 1].t : loopDur;
    const lineSpan = Math.max(2.2, (nextStart - line.t) * 0.78);
    const words = line.words;
    const wordStep = lineSpan / words.length;

    const twoRows = words.length >= 6;
    const split = twoRows ? Math.ceil(words.length / 2) : words.length;
    const placed = [];

    for (let i = 0; i < words.length; i++) {
      const row = twoRows && i >= split ? 1 : 0;
      const rowCount = row === 0 ? split : words.length - split;
      const idxInRow = row === 0 ? i : i - split;
      const frac = rowCount <= 1 ? 0.5 : idxInRow / (rowCount - 1);
      const spanW = Math.min(lyrW * 0.80, rowCount * 88);
      const cx = lyrW * 0.5 - spanW * 0.5 + frac * spanW;
      const baseY = twoRows ? (row === 0 ? lyrH * 0.34 : lyrH * 0.70) : lyrH * 0.52;
      const arcY = Math.sin(frac * Math.PI * 1.15 + activeLineIdx * 1.4) * (twoRows ? 11 : 18);
      const appear = line.t + i * wordStep;
      const floatY = Math.sin(timeSec * 1.8 + i * 1.3) * 2.5;
      placed.push({
        text: words[i],
        x: cx,
        y: baseY + arcY + floatY,
        appear,
        row,
        isFocus: i === line.focus
      });
    }

    let newestIdx = -1;
    for (let i = 0; i < placed.length; i++) {
      if (pos >= placed[i].appear) newestIdx = i;
    }

    // Guide arcs between words in same row
    for (let i = 1; i <= newestIdx; i++) {
      const a = placed[i - 1];
      const b = placed[i];
      if (a.row !== b.row) continue;
      const age = pos - b.appear;
      const p = Math.min(1, Math.max(0, age / 0.32));
      const ease = 1 - Math.pow(1 - p, 3);
      const midX = (a.x + b.x) * 0.5;
      const midY = (a.y + b.y) * 0.5 + (i % 2 === 0 ? -12 : 12);
      const tipX = (1 - ease) * (1 - ease) * a.x + 2 * (1 - ease) * ease * midX + ease * ease * b.x;
      const tipY = (1 - ease) * (1 - ease) * a.y + 2 * (1 - ease) * ease * midY + ease * ease * b.y;

      lyricsCtx.strokeStyle = i === newestIdx ? "rgba(180, 240, 48, 0.55)" : "rgba(242, 244, 240, 0.16)";
      lyricsCtx.lineWidth = i === newestIdx ? 1.4 : 1;
      lyricsCtx.beginPath();
      lyricsCtx.moveTo(a.x, a.y);
      lyricsCtx.quadraticCurveTo(midX, midY, tipX, tipY);
      lyricsCtx.stroke();

      if (i === newestIdx) {
        drawFourStar(lyricsCtx, tipX, tipY, p < 0.98 ? 5.5 : 3.5, "rgba(180, 240, 48, 0.92)");
      }
    }

    // Smoothly gliding firefly motes
    if (newestIdx >= 0) {
      const target = placed[newestIdx];
      const follow = 1 - Math.exp(-dt * 4.5);
      moteX += (target.x - moteX) * follow;
      moteY += (target.y - moteY) * follow;

      for (let m = 0; m < 4; m++) {
        const ang = m * 1.7 + timeSec * (0.65 + m * 0.16) * (m % 2 === 0 ? 1 : -1);
        const mx = moteX + Math.cos(ang) * (34 + m * 12);
        const my = moteY + Math.sin(ang * 1.15) * (18 + m * 6);
        const tw = 0.4 + 0.6 * (0.5 + 0.5 * Math.sin(timeSec * 3.8 + m * 2.1));
        drawFourStar(lyricsCtx, mx, my, 2.2 + tw * 1.8, m % 2 === 0 ? `rgba(180,240,48,${(tw * 0.65).toFixed(2)})` : `rgba(242,244,240,${(tw * 0.45).toFixed(2)})`);
      }
    }

    // Draw words
    lyricsCtx.textAlign = "center";
    lyricsCtx.textBaseline = "middle";
    for (let i = 0; i <= newestIdx; i++) {
      const wObj = placed[i];
      const age = pos - wObj.appear;
      const tIn = Math.min(1, Math.max(0, age / 0.34));
      const ease = 1 - Math.pow(1 - tIn, 3.5);
      const isNew = i === newestIdx;
      const rise = (1 - ease) * 12;
      const sz = wObj.isFocus ? 25 : 19;
      const alpha = ease * (isNew || wObj.isFocus ? 1 : 0.68);

      lyricsCtx.save();
      lyricsCtx.translate(wObj.x, wObj.y + rise);
      const sc = (0.88 + 0.12 * ease) * (wObj.isFocus && tIn < 1 ? 1 + Math.sin(tIn * Math.PI) * 0.12 : 1);
      lyricsCtx.scale(sc, sc);
      lyricsCtx.font = `${wObj.isFocus ? 600 : 500} ${sz}px "Instrument Sans", sans-serif`;

      // Crisp legibility shadow
      lyricsCtx.fillStyle = `rgba(0, 0, 0, ${(alpha * 0.55).toFixed(2)})`;
      lyricsCtx.fillText(wObj.text, 1.2, 1.8);

      lyricsCtx.fillStyle = wObj.isFocus
        ? `rgba(180, 240, 48, ${alpha.toFixed(2)})`
        : `rgba(242, 244, 240, ${alpha.toFixed(2)})`;
      lyricsCtx.fillText(wObj.text, 0, 0);
      lyricsCtx.restore();
    }
  }

  // --- Music Controls + Optional Real Web Audio API FFT Equalizer ---
  const eqCanvas = document.getElementById("eq-canvas");
  const eqCtx = eqCanvas ? eqCanvas.getContext("2d") : null;
  let eqW = 290, eqH = 36;
  const EQ_BANDS = 28;
  const eqSmooth = new Float32Array(EQ_BANDS);
  let audioCtx = null;
  let analyser = null;
  let freqData = null;
  let synthTimer = null;

  function resizeEqCanvas() {
    if (!eqCanvas || !eqCtx) return;
    const r = eqCanvas.getBoundingClientRect();
    const dpr = Math.min(window.devicePixelRatio || 1, 2);
    eqW = Math.max(120, Math.floor(r.width));
    eqH = Math.max(24, Math.floor(r.height));
    eqCanvas.width = Math.floor(eqW * dpr);
    eqCanvas.height = Math.floor(eqH * dpr);
    eqCtx.setTransform(dpr, 0, 0, dpr, 0, 0);
  }
  resizeEqCanvas();

  function toggleWebAudioSynth() {
    const btn = document.getElementById("btn-audio-synth");
    if (state.audioOn) {
      state.audioOn = false;
      clearInterval(synthTimer);
      synthTimer = null;
      if (audioCtx) {
        audioCtx.close().catch(() => {});
        audioCtx = null;
        analyser = null;
      }
      if (btn) btn.textContent = "Audio Pulse: Off";
      showToast("Synthesizer muted");
      return;
    }

    try {
      const Ctx = window.AudioContext || window.webkitAudioContext;
      audioCtx = new Ctx();
      analyser = audioCtx.createAnalyser();
      analyser.fftSize = 128;
      analyser.smoothingTimeConstant = 0.72;
      freqData = new Uint8Array(analyser.frequencyBinCount);

      const master = audioCtx.createGain();
      master.gain.value = 0.08;
      master.connect(analyser);
      analyser.connect(audioCtx.destination);

      const notes = [110, 130.81, 146.83, 164.81, 196.0, 220.0];
      let step = 0;

      const triggerPulse = () => {
        if (!audioCtx || !state.playing || state.gameModeSim) return;
        const now = audioCtx.currentTime;
        const osc = audioCtx.createOscillator();
        const sub = audioCtx.createOscillator();
        const g = audioCtx.createGain();
        osc.type = "triangle";
        sub.type = "sine";
        const freq = notes[step % notes.length];
        osc.frequency.setValueAtTime(freq * 2, now);
        sub.frequency.setValueAtTime(freq * 0.5, now);
        g.gain.setValueAtTime(0.001, now);
        g.gain.exponentialRampToValueAtTime(0.9, now + 0.03);
        g.gain.exponentialRampToValueAtTime(0.001, now + 0.42);
        osc.connect(g);
        sub.connect(g);
        g.connect(master);
        osc.start(now);
        sub.start(now);
        osc.stop(now + 0.44);
        sub.stop(now + 0.44);
        step++;
      };

      triggerPulse();
      synthTimer = setInterval(triggerPulse, 480);
      state.audioOn = true;
      if (btn) btn.textContent = "Audio Pulse: On (FFT)";
      showToast("Live Web Audio FFT active");
    } catch {
      showToast("Web Audio unavailable in this browser");
    }
  }

  document.getElementById("btn-audio-synth")?.addEventListener("click", toggleWebAudioSynth);

  function renderEqualizer(timeSec) {
    if (!eqCtx || !state.widgets.music) return;
    eqCtx.clearRect(0, 0, eqW, eqH);

    if (state.audioOn && analyser && freqData && state.playing && !state.gameModeSim) {
      analyser.getByteFrequencyData(freqData);
      for (let i = 0; i < EQ_BANDS; i++) {
        const distCenter = Math.abs((i + 0.5) / EQ_BANDS - 0.5) * 2;
        const bin = Math.min(freqData.length - 1, Math.floor(distCenter * 22));
        const target = freqData[bin] / 255;
        eqSmooth[i] += (target - eqSmooth[i]) * 0.35;
      }
    } else {
      for (let i = 0; i < EQ_BANDS; i++) {
        const distCenter = Math.abs((i + 0.5) / EQ_BANDS - 0.5) * 2;
        const beat = Math.pow(0.5 + 0.5 * Math.sin(timeSec * 4.2), 2);
        const wave = 0.5 + 0.5 * Math.sin(timeSec * 5.8 - distCenter * 4.5 + i * 0.4);
        const target = state.playing && !state.gameModeSim
          ? Math.max(0.06, (1 - distCenter * 0.65) * (0.28 + beat * 0.45 + wave * 0.25))
          : 0.04;
        eqSmooth[i] += (target - eqSmooth[i]) * 0.22;
      }
    }

    const gap = 3;
    const barW = Math.max(2, (eqW - gap * (EQ_BANDS - 1)) / EQ_BANDS);

    if (state.eqStyle === "wave") {
      eqCtx.beginPath();
      for (let i = 0; i < EQ_BANDS; i++) {
        const x = (i / (EQ_BANDS - 1)) * eqW;
        const y = eqH - 2 - eqSmooth[i] * (eqH - 6);
        if (i === 0) eqCtx.moveTo(x, y);
        else eqCtx.lineTo(x, y);
      }
      eqCtx.lineTo(eqW, eqH);
      eqCtx.lineTo(0, eqH);
      eqCtx.closePath();
      eqCtx.fillStyle = "rgba(180, 240, 48, 0.14)";
      eqCtx.fill();

      eqCtx.beginPath();
      for (let i = 0; i < EQ_BANDS; i++) {
        const x = (i / (EQ_BANDS - 1)) * eqW;
        const y = eqH - 2 - eqSmooth[i] * (eqH - 6);
        if (i === 0) eqCtx.moveTo(x, y);
        else eqCtx.lineTo(x, y);
      }
      eqCtx.strokeStyle = "#B4F030";
      eqCtx.lineWidth = 1.8;
      eqCtx.stroke();
    } else if (state.eqStyle === "led") {
      const segH = 4, segG = 2;
      const maxSegs = Math.floor(eqH / (segH + segG));
      for (let i = 0; i < EQ_BANDS; i++) {
        const x = i * (barW + gap);
        const lit = Math.max(1, Math.round(eqSmooth[i] * maxSegs));
        for (let s = 0; s < lit; s++) {
          const y = eqH - (s + 1) * segH - s * segG;
          eqCtx.fillStyle = s === lit - 1 && lit > 3 ? "#F2F4F0" : "#B4F030";
          eqCtx.fillRect(x, y, barW, segH);
        }
      }
    } else {
      // Mirrored Bars
      for (let i = 0; i < EQ_BANDS; i++) {
        const x = i * (barW + gap);
        const bh = Math.max(3, eqSmooth[i] * (eqH - 4));
        const y = (eqH - bh) * 0.5;
        eqCtx.fillStyle = "#B4F030";
        eqCtx.fillRect(x, y, barW, bh);
      }
    }
  }

  function syncTrackUi() {
    const tr = TRACKS[state.trackIdx];
    const tEl = document.getElementById("sim-track-title");
    const aEl = document.getElementById("sim-track-artist");
    const dEl = document.getElementById("sim-dur-lbl");
    const playBtn = document.getElementById("sim-play");
    const artEl = document.getElementById("sim-music-art");
    if (tEl) tEl.textContent = tr.title;
    if (aEl) aEl.textContent = tr.artist;
    if (dEl) dEl.textContent = formatMmSs(tr.duration);
    if (playBtn) playBtn.textContent = state.playing ? "||" : "▶";
    if (artEl) artEl.classList.toggle("playing", state.playing && !state.gameModeSim);
  }

  function formatMmSs(sec) {
    const s = Math.max(0, Math.floor(sec));
    return `${Math.floor(s / 60)}:${String(s % 60).padStart(2, "0")}`;
  }

  document.getElementById("sim-play")?.addEventListener("click", (e) => {
    e.stopPropagation();
    state.playing = !state.playing;
    syncTrackUi();
  });
  document.getElementById("sim-prev")?.addEventListener("click", (e) => {
    e.stopPropagation();
    state.trackIdx = (state.trackIdx - 1 + TRACKS.length) % TRACKS.length;
    state.trackSec = 0;
    syncTrackUi();
  });
  document.getElementById("sim-next")?.addEventListener("click", (e) => {
    e.stopPropagation();
    state.trackIdx = (state.trackIdx + 1) % TRACKS.length;
    state.trackSec = 0;
    syncTrackUi();
  });
  document.getElementById("sim-seek-bar")?.addEventListener("click", (e) => {
    e.stopPropagation();
    const r = e.currentTarget.getBoundingClientRect();
    const frac = Math.min(1, Math.max(0, (e.clientX - r.left) / r.width));
    state.trackSec = frac * TRACKS[state.trackIdx].duration;
  });

  document.querySelectorAll("[data-eq-style]").forEach((btn) => {
    btn.addEventListener("click", () => {
      state.eqStyle = btn.dataset.eqStyle;
      document.querySelectorAll("[data-eq-style]").forEach((b) => b.classList.toggle("active", b === btn));
    });
  });

  // --- Draggable Widgets inside Desktop Stage ---
  const desktopStage = document.getElementById("desktop-stage");
  const dragPosLbl = document.getElementById("stage-drag-pos");

  document.querySelectorAll(".sim-widget").forEach((el) => {
    let dragging = false, startX = 0, startY = 0, origL = 0, origT = 0;

    el.addEventListener("pointerdown", (e) => {
      if (e.target.closest("button, .music-seek-bar")) return;
      dragging = true;
      el.setPointerCapture(e.pointerId);
      const stageRect = desktopStage.getBoundingClientRect();
      const elRect = el.getBoundingClientRect();
      origL = elRect.left - stageRect.left;
      origT = elRect.top - stageRect.top;
      el.classList.add("custom-pos", "dragging");
      el.style.left = `${origL}px`;
      el.style.top = `${origT}px`;
      el.style.bottom = "auto";
      startX = e.clientX;
      startY = e.clientY;
    });

    el.addEventListener("pointermove", (e) => {
      if (!dragging) return;
      const stageRect = desktopStage.getBoundingClientRect();
      const maxL = Math.max(0, stageRect.width - el.offsetWidth);
      const maxT = Math.max(0, stageRect.height - el.offsetHeight);
      const nx = Math.min(maxL, Math.max(0, origL + (e.clientX - startX)));
      const ny = Math.min(maxT, Math.max(0, origT + (e.clientY - startY)));
      el.style.left = `${nx}px`;
      el.style.top = `${ny}px`;
      if (dragPosLbl) dragPosLbl.textContent = `${el.dataset.widget.toUpperCase()} · X:${Math.round(nx)} Y:${Math.round(ny)}`;
    });

    const endDrag = () => {
      if (!dragging) return;
      dragging = false;
      el.classList.remove("dragging");
    };
    el.addEventListener("pointerup", endDrag);
    el.addEventListener("pointercancel", endDrag);
  });

  function resetSandboxLayout() {
    const wc = document.getElementById("w-clock");
    const wl = document.getElementById("w-lyrics");
    const wm = document.getElementById("w-music");
    if (wc) { wc.classList.remove("custom-pos"); wc.style.cssText = ""; }
    if (wl) { wl.classList.remove("custom-pos"); wl.style.cssText = ""; }
    if (wm) { wm.classList.remove("custom-pos"); wm.style.cssText = ""; }
    if (dragPosLbl) dragPosLbl.textContent = "LAYOUT RESET";
  }
  document.getElementById("btn-reset-layout")?.addEventListener("click", resetSandboxLayout);

  // --- Interactive Parabolic Wave Magnification Dock ---
  const dockEl = document.getElementById("sim-dock");
  const dockItems = dockEl ? Array.from(dockEl.querySelectorAll(".dock-item")) : [];
  const dockScales = new Float32Array(dockItems.length).fill(1);
  let dockHoverX = null;

  if (dockEl) {
    dockEl.addEventListener("pointermove", (e) => {
      dockHoverX = e.clientX;
    });
    dockEl.addEventListener("pointerleave", () => {
      dockHoverX = null;
    });
    dockItems.forEach((item) => {
      item.addEventListener("click", () => {
        const app = item.dataset.app || "Desktop";
        const activeAppEl = document.getElementById("sim-active-app");
        if (activeAppEl) activeAppEl.textContent = app;
        showToast(`Focused ${app} in sandbox`);
      });
    });
  }

  document.querySelectorAll("#sim-ws-dots span").forEach((dot) => {
    dot.addEventListener("click", () => {
      document.querySelectorAll("#sim-ws-dots span").forEach((d) => d.classList.toggle("active", d === dot));
    });
  });

  function stepDockPhysics() {
    let anyMoving = dockHoverX !== null;
    for (let i = 0; i < dockItems.length; i++) {
      let target = 1.0;
      if (dockHoverX !== null) {
        const r = dockItems[i].getBoundingClientRect();
        const dist = Math.abs(dockHoverX - (r.left + r.width * 0.5));
        const radius = 84;
        if (dist < radius) {
          const norm = dist / radius;
          target = 1.0 + 0.52 * (0.5 * (1 + Math.cos(norm * Math.PI)));
        }
      }
      const next = dockScales[i] + (target - dockScales[i]) * 0.24;
      if (Math.abs(next - dockScales[i]) > 0.0008 || Math.abs(next - 1.0) > 0.001) {
        anyMoving = true;
      }
      dockScales[i] = Math.abs(next - 1.0) <= 0.001 && dockHoverX === null ? 1.0 : next;
      if (anyMoving) {
        const sc = dockScales[i];
        const lift = (sc - 1.0) * 18;
        dockItems[i].style.transform = sc === 1.0 ? "" : `translateY(${(-lift).toFixed(2)}px) scale(${sc.toFixed(3)})`;
      }
    }
  }

  // --- Sandbox Sidebar Switches, Wallpaper Speed & Game Mode Simulator ---
  function syncSandboxVisibility() {
    document.getElementById("w-clock")?.classList.toggle("off", !state.widgets.clock);
    document.getElementById("w-lyrics")?.classList.toggle("off", !state.widgets.lyrics);
    document.getElementById("w-music")?.classList.toggle("off", !state.widgets.music);
    document.getElementById("sim-dock-wrap")?.classList.toggle("hidden", !state.widgets.dock);
    document.getElementById("sim-toolbar")?.classList.toggle("hidden", !state.widgets.toolbar);
    if (wpCanvas) wpCanvas.style.opacity = state.widgets.wallpaper ? "1" : "0.08";

    const count = Object.values(state.widgets).filter(Boolean).length;
    const countEl = document.getElementById("wc-active-count");
    if (countEl) countEl.textContent = `${count} ON`;
  }

  document.querySelectorAll("[data-toggle-widget]").forEach((btn) => {
    btn.addEventListener("click", () => {
      const k = btn.dataset.toggleWidget;
      state.widgets[k] = !state.widgets[k];
      btn.classList.toggle("on", state.widgets[k]);
      syncSandboxVisibility();
    });
  });

  const wpSlider = document.getElementById("wp-speed-slider");
  const wpValLbl = document.getElementById("wp-speed-val");
  wpSlider?.addEventListener("input", () => {
    state.wpSpeed = parseFloat(wpSlider.value);
    if (wpValLbl) wpValLbl.textContent = `${state.wpSpeed.toFixed(1)}X`;
  });

  function setGameModeSim(active) {
    state.gameModeSim = active;
    document.getElementById("sim-game-overlay")?.classList.toggle("active", active);
    const stageStatus = document.getElementById("stage-status");
    if (stageStatus) {
      stageStatus.textContent = active
        ? "GAME MODE ACTIVE · ALL OVERLAYS SUSPENDED (0.0% CPU)"
        : "WALLPAPER LAYER: ACTIVE · DRAG ANY WIDGET";
    }
    setTelemetryMode(active ? "occluded" : "active");
    syncTrackUi();
  }

  document.getElementById("btn-sim-game")?.addEventListener("click", () => setGameModeSim(true));
  document.getElementById("btn-exit-game")?.addEventListener("click", () => setGameModeSim(false));

  // =========================================================================
  // 7. 9-MODULE ARCHITECTURAL INSPECTOR
  // =========================================================================
  const MODULES = [
    {
      id: "lyrics",
      num: "01",
      cat: "AUDIO",
      ver: "V1.1",
      name: "Live Synced Lyrics",
      short: "Floating constellation or scrolling desktop lyrics with word focus and smooth firefly flow.",
      desc: "Real-time Windows SMTC synced lyrics with multi-row floating constellation phrasing, non-colliding line alternation, word-to-word guide arcs, per-song timing offsets, and an on-screen placement zone editor.",
      features: [
        "Floating Constellation mode or Classic Scroll layout",
        "Natural 2-row phrasing & continuous orbiting firefly motes",
        "Auto provider fallback: LyricsPlus, LRCLIB, NetEase, Lyrics.ovh",
        "Optional Gemini AI + offline local word-focus analyzer"
      ],
      api: "WinRT SMTC + ULW Indirect",
      load: "0.0% CPU (Occluded)",
      sandboxKey: "lyrics"
    },
    {
      id: "music",
      num: "02",
      cat: "AUDIO",
      ver: "V2.5",
      name: "Music & Equalizer",
      short: "Composable desktop media player with real-time WASAPI loopback FFT spectrum.",
      desc: "Drag-and-drop 2D composable player supporting Spotify, YouTube Music, Apple Music, and browsers, paired with a zero-allocation audio spectrum visualizer and optional Always-on-Top track change toasts.",
      features: [
        "Mirrored Bars, Smooth Wave, Segmented LED & Pulse Outline",
        "Per-app audio whitelist / blacklist filtering",
        "Dynamic album-art accent extraction & beat-reactive glow",
        "Zero-CPU silence sleep & instant occlusion shutdown"
      ],
      api: "WASAPI Loopback + SMTC",
      load: "0.0% CPU (Silent/Covered)",
      sandboxKey: "music"
    },
    {
      id: "clock",
      num: "03",
      cat: "VISUAL",
      ver: "V2.6",
      name: "Desktop Clock & Rainmeter",
      short: "Editorial desktop clocks plus verbatim Rainmeter (.rmskin / .ini) clock import.",
      desc: "Choose from curated presets with 1-click Google Font downloads, or import any Rainmeter .rmskin package—extracting strictly the clock meters and matching fonts verbatim while leaving every unrelated widget untouched.",
      features: [
        "Native Rainmeter clock renderer (r/R anchors, InlineSetting, Shapes)",
        "Extracts only clock skins & clock fonts from .rmskin packages",
        "Minute-synced wake timer (sleeps 59.9s per minute when seconds off)",
        "Shareable .wwc presets with drag-and-drop line ordering"
      ],
      api: "GDI+ DIB + Direct .rmskin Parser",
      load: "0.0% CPU (Minute Tick)",
      sandboxKey: "clock"
    },
    {
      id: "wallpaper",
      num: "07",
      cat: "VISUAL",
      ver: "V1.4",
      name: "Live Wallpaper",
      short: "Hardware-accelerated DXVA video wallpaper with Home & Lock Screen sync.",
      desc: "Plays MP4/WMV/MKV/WEBM wallpapers via native Windows Media Foundation MFPlay directly behind desktop icons on Windows 10 and Windows 11 24H2+ Raised Desktop.",
      features: [
        "Native DXVA hardware decode (no Chromium or libmpv overhead)",
        "One-click first-frame sync to Windows Home & Lock Screen",
        "Auto-pauses video decode immediately when covered by maximized apps",
        "Resolution, FPS, brightness, contrast & saturation baking cache"
      ],
      api: "MFPlay DXVA + IDesktopWallpaper",
      load: "0.0% GPU (Paused Covered)",
      sandboxKey: "wallpaper"
    },
    {
      id: "streamdeck",
      num: "04",
      cat: "SYSTEM",
      ver: "V1.3",
      name: "Stream Deck",
      short: "Global macro deck with smart window toggling, per-app audio & Spotify PKCE.",
      desc: "Turn any key combination or mouse side-button into instant desktop automation: launch or minimize/restore apps, control per-app or Spotify volume, and display crisp Precision Matte HUD flyouts.",
      features: [
        "Smart app launch / focus / minimize toggle macros",
        "Built-in Spotify PKCE OAuth with automatic token refresh",
        "Per-app WASAPI audio session volume & mute control",
        "Customizable on-screen HUD flyouts with zero hook lag"
      ],
      api: "Win32 Hotkeys + CoreAudio",
      load: "0.0% CPU (Event-Driven)",
      sandboxKey: null
    },
    {
      id: "gamemode",
      num: "05",
      cat: "SYSTEM",
      ver: "V1.0",
      name: "Universal Game Mode",
      short: "Auto-detects fullscreen & borderless games to pause selected widgets for peak FPS.",
      desc: "Monitors Direct3D exclusive fullscreen and borderless fullscreen windows to suspend your chosen widgets while gaming, then resumes them cleanly the moment you exit.",
      features: [
        "Exclusive D3D, Borderless Fullscreen, or Both detection modes",
        "Centralized per-widget pause switches inside Game Mode",
        "Custom Always-Pause game list & Never-Pause ignore list",
        "Keeps Stream Deck active while pausing visual overlays"
      ],
      api: "SHQueryUserNotificationState",
      load: "0.0% CPU (1.5s Poll)",
      sandboxKey: "gamemode"
    },
    {
      id: "discordrpc",
      num: "06",
      cat: "SYSTEM",
      ver: "V1.2",
      name: "Discord RPC",
      short: "Custom Discord Rich Presence manager with live preview and saved profiles.",
      desc: "Craft custom Discord statuses with activity types, large/small assets, elapsed or remaining timestamps, party size steppers, and clickable profile buttons over native named pipes.",
      features: [
        "Direct Discord IPC named-pipe client (zero third-party libraries)",
        "Live dark profile card preview directly inside settings",
        "Multiple saved profiles with instant 1-click switching",
        "Supports Playing, Listening, Watching & Competing states"
      ],
      api: "Win32 Named Pipes IPC",
      load: "0.0% CPU (Idle Pipe)",
      sandboxKey: null
    },
    {
      id: "dock",
      num: "08",
      cat: "SHELL",
      ver: "V1.1",
      name: "Desktop Dock",
      short: "Floating application dock with DWM VSync parabolic magnification & custom Start.",
      desc: "A native layered desktop dock featuring critically-damped macOS wave magnification, live running-app indicators, taskbar pin import, optional native taskbar hiding, and smart edge auto-hide.",
      features: [
        "DWM VSync-locked parabolic hover wave (0% CPU when idle)",
        "Imports existing Windows taskbar pins in one click",
        "Custom Start menu with Win-key interception option",
        "Never, OnOverlap, or Always edge auto-hide modes"
      ],
      api: "DwmFlush + Layered DIB",
      load: "0.0% CPU (Event Wake)",
      sandboxKey: "dock"
    },
    {
      id: "toolbar",
      num: "09",
      cat: "SHELL",
      ver: "V1.2",
      name: "Fancy Toolbar",
      short: "Modular 3-zone top or bottom status bar with telemetry, workspaces & power modal.",
      desc: "Build a clean, flat multi-monitor status bar with reorderable Left, Center, and Right module zones covering virtual desktops, focused app, CPU/RAM/GPU/Net telemetry, inline media, audio, and system power.",
      features: [
        "Full Bar, Floating Bar & Floating Pills layout styles",
        "3-zone drag/order module builder across 14+ system modules",
        "Multi-monitor support with smart window-overlap auto-hide",
        "Interactive calendar, quick settings & custom power modal"
      ],
      api: "Win32 Per-Monitor Layered",
      load: "0.0% CPU (2s Idle Poll)",
      sandboxKey: "toolbar"
    }
  ];

  const ledgerEl = document.getElementById("module-ledger");
  let selectedModId = MODULES[0].id;

  function renderModuleInspector(mod) {
    selectedModId = mod.id;
    document.querySelectorAll(".mod-tile").forEach((t) => {
      t.classList.toggle("selected", t.dataset.modId === mod.id);
    });
    document.getElementById("mi-kicker").textContent = `MODULE ${mod.num} · ${mod.cat}`;
    document.getElementById("mi-title").textContent = mod.name;
    document.getElementById("mi-ver").textContent = mod.ver;
    document.getElementById("mi-desc").textContent = mod.desc;
    document.getElementById("mi-api").textContent = mod.api;
    document.getElementById("mi-load").textContent = mod.load;

    const listEl = document.getElementById("mi-features");
    listEl.innerHTML = "";
    mod.features.forEach((f) => {
      const li = document.createElement("li");
      li.textContent = f;
      listEl.appendChild(li);
    });

    const tryBtn = document.getElementById("mi-try-btn");
    if (tryBtn) {
      tryBtn.textContent = mod.sandboxKey === "gamemode"
        ? "Test Game Mode in Sandbox"
        : mod.sandboxKey
          ? "Preview in Live Sandbox"
          : "Included in Installer";
    }
  }

  if (ledgerEl) {
    MODULES.forEach((mod) => {
      const tile = document.createElement("button");
      tile.type = "button";
      tile.className = "mod-tile";
      tile.dataset.modId = mod.id;
      tile.dataset.cat = mod.cat;
      tile.innerHTML = `
        <div class="mod-tile-top">
          <span class="mod-num pm-micro">${mod.num}</span>
          <span class="mod-tag pm-micro">${mod.cat}</span>
        </div>
        <h3>${escapeHtml(mod.name)}</h3>
        <p>${escapeHtml(mod.short)}</p>
      `;
      tile.addEventListener("click", () => renderModuleInspector(mod));
      ledgerEl.appendChild(tile);
    });
    renderModuleInspector(MODULES[0]);
  }

  document.querySelectorAll("#module-filter-seg button").forEach((btn) => {
    btn.addEventListener("click", () => {
      const f = btn.dataset.filter;
      document.querySelectorAll("#module-filter-seg button").forEach((b) => b.classList.toggle("active", b === btn));
      let firstVisible = null;
      document.querySelectorAll(".mod-tile").forEach((tile) => {
        const show = f === "ALL" || tile.dataset.cat === f;
        tile.classList.toggle("filtered-out", !show);
        if (show && !firstVisible) firstVisible = tile.dataset.modId;
      });
      if (firstVisible) {
        const found = MODULES.find((m) => m.id === firstVisible);
        if (found) renderModuleInspector(found);
      }
    });
  });

  document.getElementById("mi-try-btn")?.addEventListener("click", () => {
    const mod = MODULES.find((m) => m.id === selectedModId);
    if (!mod) return;
    document.getElementById("workbench")?.scrollIntoView({ behavior: "smooth" });
    if (mod.sandboxKey === "gamemode") {
      setTimeout(() => setGameModeSim(true), 350);
    } else if (mod.sandboxKey && mod.sandboxKey in state.widgets) {
      setGameModeSim(false);
      state.widgets[mod.sandboxKey] = true;
      document.querySelector(`[data-toggle-widget="${mod.sandboxKey}"]`)?.classList.add("on");
      syncSandboxVisibility();
      showToast(`${mod.name} active in sandbox`);
    }
  });

  // =========================================================================
  // 8. CTRL+ALT+M INTERACTIVE COMMAND PALETTE
  // =========================================================================
  const cmdBackdrop = document.getElementById("cmd-backdrop");
  const cmdInput = document.getElementById("cmd-input");
  const cmdResults = document.getElementById("cmd-results");
  let cmdIndex = 0;

  const COMMANDS = [
    { label: "Download Setup Installer (.exe)", tag: "INSTALL", run: () => { window.location.href = state.installerUrl; } },
    { label: "Download Portable Archive (.zip)", tag: "PORTABLE", run: () => { window.location.href = state.portableUrl; } },
    { label: "Copy PowerShell Install Command", tag: "CLI", run: () => { state.dlMode = "cli"; syncDownloadConsole(); document.getElementById("btn-copy-cli")?.click(); } },
    { label: "Clock: Preview Windows Lockscreen", tag: "SANDBOX", run: () => { document.querySelector('[data-clock-preset="lock"]')?.click(); document.getElementById("workbench")?.scrollIntoView({ behavior: "smooth" }); } },
    { label: "Clock: Preview Mond Editorial", tag: "SANDBOX", run: () => { document.querySelector('[data-clock-preset="mond"]')?.click(); document.getElementById("workbench")?.scrollIntoView({ behavior: "smooth" }); } },
    { label: "Toggle Live Web Audio FFT Equalizer", tag: "AUDIO", run: () => toggleWebAudioSynth() },
    { label: "Simulate Fullscreen Game Mode", tag: "SYSTEM", run: () => { document.getElementById("workbench")?.scrollIntoView({ behavior: "smooth" }); setGameModeSim(!state.gameModeSim); } },
    { label: "Reset Sandbox Widget Positions", tag: "SANDBOX", run: () => resetSandboxLayout() },
    ...MODULES.map((m) => ({
      label: `Inspect Module: ${m.name}`,
      tag: m.cat,
      run: () => {
        renderModuleInspector(m);
        document.getElementById("modules")?.scrollIntoView({ behavior: "smooth" });
      }
    }))
  ];

  let filteredCmds = COMMANDS;

  function syncCommandSelection() {
    if (!cmdResults) return;
    const items = cmdResults.querySelectorAll(".cmd-item");
    items.forEach((el, idx) => {
      const isAct = idx === cmdIndex;
      el.classList.toggle("active", isAct);
      if (isAct) el.scrollIntoView({ block: "nearest" });
    });
  }

  function renderCommands() {
    if (!cmdResults) return;
    const q = (cmdInput?.value || "").trim().toLowerCase();
    filteredCmds = q
      ? COMMANDS.filter((c) => c.label.toLowerCase().includes(q) || c.tag.toLowerCase().includes(q))
      : COMMANDS;
    if (cmdIndex >= filteredCmds.length) cmdIndex = 0;

    cmdResults.innerHTML = "";
    filteredCmds.forEach((cmd, idx) => {
      const btn = document.createElement("button");
      btn.type = "button";
      btn.className = `cmd-item${idx === cmdIndex ? " active" : ""}`;
      btn.innerHTML = `<span>${escapeHtml(cmd.label)}</span><span class="cmd-item-tag pm-micro">${cmd.tag}</span>`;
      btn.addEventListener("mouseenter", () => {
        cmdIndex = idx;
        syncCommandSelection();
      });
      btn.addEventListener("click", () => {
        closeCommandPalette();
        cmd.run();
      });
      cmdResults.appendChild(btn);
    });
  }

  function openCommandPalette() {
    if (!cmdBackdrop) return;
    cmdBackdrop.classList.add("open");
    if (cmdInput) {
      cmdInput.value = "";
      setTimeout(() => cmdInput.focus(), 20);
    }
    cmdIndex = 0;
    renderCommands();
  }

  function closeCommandPalette() {
    cmdBackdrop?.classList.remove("open");
  }

  document.getElementById("btn-cmd")?.addEventListener("click", openCommandPalette);
  cmdBackdrop?.addEventListener("click", (e) => {
    if (e.target === cmdBackdrop) closeCommandPalette();
  });
  cmdInput?.addEventListener("input", () => {
    cmdIndex = 0;
    renderCommands();
  });

  window.addEventListener("keydown", (e) => {
    if (e.ctrlKey && e.altKey && e.key.toLowerCase() === "m") {
      e.preventDefault();
      if (cmdBackdrop?.classList.contains("open")) closeCommandPalette();
      else openCommandPalette();
      return;
    }
    if (!cmdBackdrop?.classList.contains("open")) return;
    if (e.key === "Escape") {
      closeCommandPalette();
    } else if (e.key === "ArrowDown") {
      e.preventDefault();
      cmdIndex = (cmdIndex + 1) % Math.max(1, filteredCmds.length);
      syncCommandSelection();
    } else if (e.key === "ArrowUp") {
      e.preventDefault();
      cmdIndex = (cmdIndex - 1 + Math.max(1, filteredCmds.length)) % Math.max(1, filteredCmds.length);
      syncCommandSelection();
    } else if (e.key === "Enter" && filteredCmds[cmdIndex]) {
      e.preventDefault();
      const action = filteredCmds[cmdIndex];
      closeCommandPalette();
      action.run();
    }
  });

  // =========================================================================
  // 9. UNIFIED REQUESTANIMATIONFRAME LOOP (Full 60/120 FPS, Off-Screen Sleep)
  // =========================================================================
  let lastTs = performance.now();
  let bgTime = 0;
  let wpTime = 0;
  let smoothMx = 0.5;
  let smoothMy = 0.5;
  let hasMouse = false;
  let workbenchVisible = true;

  window.addEventListener("pointermove", () => { hasMouse = true; }, { passive: true, once: true });

  const wbEl = document.getElementById("workbench");
  if (wbEl && typeof IntersectionObserver !== "undefined") {
    new IntersectionObserver(
      (entries) => { workbenchVisible = entries[0]?.isIntersecting ?? true; },
      { rootMargin: "120px 0px" }
    ).observe(wbEl);
  }

  function tick(now) {
    requestAnimationFrame(tick);
    if (!state.pageVisible) {
      lastTs = now;
      return;
    }

    const dt = Math.min(0.05, Math.max(0.001, (now - lastTs) / 1000));
    lastTs = now;

    if (!REDUCED_MOTION) {
      bgTime += dt * 0.48;
      if (bgTopo) {
        if (hasMouse) {
          const targetMx = state.mouseX / Math.max(1, window.innerWidth);
          const targetMy = state.mouseY / Math.max(1, window.innerHeight);
          const ease = 1 - Math.exp(-dt * 9.5);
          smoothMx += (targetMx - smoothMx) * ease;
          smoothMy += (targetMy - smoothMy) * ease;
        }
        bgTopo.draw(bgTime, hasMouse ? smoothMx : -1, hasMouse ? smoothMy : -1);
      }

      if (workbenchVisible && wpTopo && state.widgets.wallpaper && !state.gameModeSim) {
        wpTime += dt * state.wpSpeed;
        wpTopo.draw(wpTime);
      }
    }

    if (state.playing && !state.gameModeSim) {
      const dur = TRACKS[state.trackIdx].duration;
      state.trackSec = (state.trackSec + dt) % dur;
      if (workbenchVisible) {
        const posEl = document.getElementById("sim-pos-lbl");
        const fillEl = document.getElementById("sim-seek-fill");
        if (posEl) posEl.textContent = formatMmSs(state.trackSec);
        if (fillEl) fillEl.style.width = `${((state.trackSec / dur) * 100).toFixed(2)}%`;
      }
    }

    if (workbenchVisible && !state.gameModeSim) {
      renderSkyLyrics(now / 1000, dt);
      renderEqualizer(now / 1000);
      stepDockPhysics();
    }
  }

  // Initial static render if reduced motion is enabled
  bgTopo?.draw(0.4);
  wpTopo?.draw(0.8);
  drawSparkline(ramCanvas, ramSamples, 100);
  drawSparkline(cpuCanvas, cpuSamples, 5.0);
  syncTrackUi();
  syncSandboxVisibility();
  requestAnimationFrame(tick);
})();
