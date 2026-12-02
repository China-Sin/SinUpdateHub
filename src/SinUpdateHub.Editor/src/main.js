import { Editor } from '@tiptap/core';
import StarterKit from '@tiptap/starter-kit';
import Underline from '@tiptap/extension-underline';
import TextStyle from '@tiptap/extension-text-style';
import Color from '@tiptap/extension-color';
import FontFamily from '@tiptap/extension-font-family';
import Highlight from '@tiptap/extension-highlight';
import TextAlign from '@tiptap/extension-text-align';
import TaskList from '@tiptap/extension-task-list';
import TaskItem from '@tiptap/extension-task-item';
import Link from '@tiptap/extension-link';
import Table from '@tiptap/extension-table';
import TableRow from '@tiptap/extension-table-row';
import TableHeader from '@tiptap/extension-table-header';
import TableCell from '@tiptap/extension-table-cell';
import Image from '@tiptap/extension-image';
import Placeholder from '@tiptap/extension-placeholder';
import { EditorState } from '@tiptap/pm/state';
import { marked } from 'marked';

(function () {
  const DEFAULT_HEADER_BG = '#2F75B5';
  const DEFAULT_FIRSTCOL_BG = '#2F75B5';
  const DEFAULT_CELL_BG = '#1E2D3D';
  const DEFAULT_FONT_FAMILY = "'Microsoft YaHei UI', 'Segoe UI', system-ui, sans-serif";

  const HEADER_COLOR_PRESETS = [
    { name: 'OneNote 蓝', hex: '#2F75B5' },
    { name: '深海蓝', hex: '#1F4E78' },
    { name: '暮紫', hex: '#5B3E96' },
    { name: '青绿', hex: '#1F7A7A' },
    { name: '森林绿', hex: '#2E7D32' },
    { name: '琥珀橙', hex: '#B26A00' },
    { name: '砖红', hex: '#A52A2A' },
    { name: '石板灰', hex: '#334155' }
  ];

  const CELL_COLOR_PRESETS = [
    { name: '深蓝灰', hex: '#1E2D3D' },
    { name: 'OneNote 浅蓝', hex: '#BDD7EE' },
    { name: '深炭灰', hex: '#1C2128' },
    { name: '深紫灰', hex: '#261E38' },
    { name: '深绿灰', hex: '#1D3126' },
    { name: '深棕灰', hex: '#2D2618' },
    { name: '浅灰白', hex: '#E2E8F0' },
    { name: '浅米黄', hex: '#FFF2CC' }
  ];

  const HIGHLIGHT_COLOR_PRESETS = [
    { name: '荧光黄（OneNote）', bg: '#FFF100', fg: '#111827' },
    { name: '荧光绿', bg: '#7CFC00', fg: '#111827' },
    { name: '天青蓝', bg: '#58D1FF', fg: '#111827' },
    { name: '亮玫粉', bg: '#FF7AD9', fg: '#111827' },
    { name: '柔和紫', bg: '#C49BFF', fg: '#111827' },
    { name: '暖琥珀', bg: '#FFB74D', fg: '#111827' },
    { name: '深红强调', bg: '#D93025', fg: '#FFFFFF' },
    { name: '深蓝强调', bg: '#1A73E8', fg: '#FFFFFF' }
  ];

  const TEXT_COLOR_PRESETS = [
    { name: '亮红', hex: '#FF6B6B' },
    { name: '暖橙', hex: '#FFA94D' },
    { name: '明黄', hex: '#FFD43B' },
    { name: '翠绿', hex: '#69DB7C' },
    { name: '天蓝', hex: '#74C0FC' },
    { name: '亮紫', hex: '#D0BFFF' },
    { name: '纯白', hex: '#FFFFFF' },
    { name: '浅灰', hex: '#9CA3AF' }
  ];

  let systemFonts = [
    { name: '微软雅黑', css: DEFAULT_FONT_FAMILY },
    { name: '宋体', css: "'SimSun', 'NSimSun', serif" },
    { name: '黑体', css: "'SimHei', 'Microsoft YaHei UI', sans-serif" },
    { name: '楷体', css: "'KaiTi', 'STKaiti', serif" },
    { name: '仿宋', css: "'FangSong', 'STFangsong', serif" },
    { name: '等线', css: "'DengXian', 'Microsoft YaHei UI', sans-serif" },
    { name: 'Consolas', css: "'Consolas', 'Cascadia Mono', monospace" }
  ];

  let editor = null;
  let currentPageId = null;
  let isProgrammatic = false;
  let isPageDirty = false;
  let changeTimer = null;
  let currentLoadSeq = 0;

  let currentHeaderBg = DEFAULT_HEADER_BG;
  let currentFirstColBg = DEFAULT_FIRSTCOL_BG;
  let currentCellBg = DEFAULT_CELL_BG;
  let currentFontFamily = DEFAULT_FONT_FAMILY;
  let currentZoomPercent = 100;
  let activeColorTarget = 'header';
  let zoomHudTimer = null;

  let currentHighlight = HIGHLIGHT_COLOR_PRESETS[0];
  let currentTextColor = TEXT_COLOR_PRESETS[0].hex;
  let activePaletteKind = null;
  let fontPopoverHasSelection = false;

  const editorHost = document.getElementById('editor-content');
  const toolbarEl = document.getElementById('ribbon-toolbar');
  const tableBar = document.getElementById('table-bar');
  const tableDim = document.getElementById('table-dim');
  const headingSelect = document.getElementById('tb-heading');

  const colorPopover = document.getElementById('color-popover');
  const colorPopTitle = document.getElementById('color-pop-title');
  const colorPopSwatches = document.getElementById('color-pop-swatches');
  const colorHexInput = document.getElementById('color-hex-input');
  const colorHexApplyBtn = document.getElementById('color-hex-apply');
  const colorResetBtn = document.getElementById('color-reset-btn');

  const fontPopover = document.getElementById('font-popover');
  const fontPopTitle = document.getElementById('font-pop-title');
  const fontPopList = document.getElementById('font-pop-list');
  const fontPopCount = document.getElementById('font-pop-count');
  const fontSearchInput = document.getElementById('font-search-input');
  const fontZoomSummary = document.getElementById('font-zoom-summary');
  const zoomResetBtn = document.getElementById('zoom-reset-btn');
  const fontResetBtn = document.getElementById('font-reset-btn');

  const textPalette = document.getElementById('text-palette');
  const textPaletteTitle = document.getElementById('text-palette-title');
  const textPaletteGrid = document.getElementById('text-palette-grid');
  const textPaletteClear = document.getElementById('text-palette-clear');

  const selectionBar = document.getElementById('selection-bar');
  const zoomHud = document.getElementById('zoom-hud');
  const imageFileInput = document.getElementById('image-file-input');
  const lightbox = document.getElementById('image-lightbox');
  const lightboxImg = document.getElementById('image-lightbox-img');

  function postToHost(payload) {
    if (window.chrome && window.chrome.webview) {
      window.chrome.webview.postMessage(payload);
    }
  }

  function normalizeHexOrNull(raw) {
    if (typeof raw !== 'string') return null;
    let t = raw.trim();
    if (!t.startsWith('#')) t = '#' + t;
    const hex = t.slice(1);
    if (/^[0-9a-f]{6}$/i.test(hex)) return '#' + hex.toUpperCase();
    if (/^[0-9a-f]{3}$/i.test(hex)) {
      return '#' + (hex[0] + hex[0] + hex[1] + hex[1] + hex[2] + hex[2]).toUpperCase();
    }
    return null;
  }

  function pickContrastForeground(hex) {
    const norm = normalizeHexOrNull(hex);
    if (!norm) return '#E6EDF3';
    const n = parseInt(norm.slice(1), 16);
    const r = (n >> 16) & 255;
    const g = (n >> 8) & 255;
    const b = n & 255;
    const luma = (0.299 * r + 0.587 * g + 0.114 * b) / 255;
    return luma >= 0.58 ? '#111827' : '#FFFFFF';
  }

  function syncToolbarSwatches() {
    const s1 = document.getElementById('tb-swatch-header');
    const s2 = document.getElementById('tb-swatch-firstcol');
    const s3 = document.getElementById('tb-swatch-cell');
    if (s1) s1.style.backgroundColor = currentHeaderBg;
    if (s2) s2.style.backgroundColor = currentFirstColBg;
    if (s3) s3.style.backgroundColor = currentCellBg;
    const hlBar = document.getElementById('tb-hl-bar');
    const fgBar = document.getElementById('tb-fg-bar');
    const selHlBar = document.getElementById('sel-hl-bar');
    const selFgBar = document.getElementById('sel-fg-bar');
    if (hlBar) hlBar.style.backgroundColor = currentHighlight.bg;
    if (fgBar) fgBar.style.backgroundColor = currentTextColor;
    if (selHlBar) selHlBar.style.backgroundColor = currentHighlight.bg;
    if (selFgBar) selFgBar.style.backgroundColor = currentTextColor;
  }

  function syncFontToolbarLabel() {
    const lbl = document.getElementById('tb-font-label');
    if (lbl) {
      lbl.textContent = currentZoomPercent === 100 ? '字体' : ('字体 ' + currentZoomPercent + '%');
    }
    if (fontZoomSummary) {
      fontZoomSummary.textContent = '当前缩放：' + currentZoomPercent + '%（正文区按 Ctrl+滚轮 缩放，Ctrl+0 还原）';
    }
  }

  function applyTableColors(colors) {
    if (!colors) return;
    const root = document.documentElement.style;
    if (colors.headerBg) {
      currentHeaderBg = colors.headerBg;
      root.setProperty('--tbl-header-bg', currentHeaderBg);
      root.setProperty('--tbl-header-fg', pickContrastForeground(currentHeaderBg));
    }
    if (colors.firstColBg) {
      currentFirstColBg = colors.firstColBg;
      root.setProperty('--tbl-firstcol-bg', currentFirstColBg);
      root.setProperty('--tbl-firstcol-fg', pickContrastForeground(currentFirstColBg));
    }
    if (colors.cellBg) {
      currentCellBg = colors.cellBg;
      root.setProperty('--tbl-cell-bg', currentCellBg);
      root.setProperty('--tbl-cell-fg', pickContrastForeground(currentCellBg));
    }
    syncToolbarSwatches();
  }

  function setCanvasZoom(nextPercent, notifyHost, showHud) {
    const clamped = Math.min(200, Math.max(50, Math.round(nextPercent / 10) * 10 || 100));
    currentZoomPercent = clamped;
    document.documentElement.style.setProperty('--editor-zoom', (currentZoomPercent / 100).toFixed(2));
    syncFontToolbarLabel();

    if (showHud && zoomHud) {
      zoomHud.textContent = currentZoomPercent + '%';
      zoomHud.classList.add('is-visible');
      if (zoomHudTimer) clearTimeout(zoomHudTimer);
      zoomHudTimer = setTimeout(() => zoomHud.classList.remove('is-visible'), 1100);
    }

    if (notifyHost) {
      postToHost({ type: 'zoomChanged', zoom: currentZoomPercent });
    }
  }

  function applyTypography(typography) {
    if (!typography) return;
    const root = document.documentElement.style;
    if (typeof typography.fontFamily === 'string' && typography.fontFamily.trim()) {
      currentFontFamily = typography.fontFamily.trim();
      root.setProperty('--editor-font-family', currentFontFamily);
    }
    if (typeof typography.zoomPercent === 'number' && typography.zoomPercent >= 50 && typography.zoomPercent <= 200) {
      setCanvasZoom(typography.zoomPercent, false, false);
    }
  }

  function getEditorHtml() {
    if (!editor) return '';
    return editor.isEmpty ? '' : editor.getHTML();
  }

  function emitContentChangedImmediate(onlyIfDirty) {
    if (!editor || !currentPageId || isProgrammatic) return;
    if (onlyIfDirty === true && !isPageDirty && !changeTimer) return;
    if (changeTimer) {
      clearTimeout(changeTimer);
      changeTimer = null;
    }
    isPageDirty = false;
    postToHost({
      type: 'contentChanged',
      pageId: currentPageId,
      loadSeq: currentLoadSeq,
      html: getEditorHtml()
    });
  }

  function scheduleContentChanged() {
    if (!editor || !currentPageId || isProgrammatic) return;
    isPageDirty = true;
    if (changeTimer) clearTimeout(changeTimer);
    const capturedPageId = currentPageId;
    const capturedSeq = currentLoadSeq;
    changeTimer = setTimeout(() => {
      changeTimer = null;
      if (!editor || isProgrammatic || currentPageId !== capturedPageId || currentLoadSeq !== capturedSeq) return;
      isPageDirty = false;
      postToHost({
        type: 'contentChanged',
        pageId: capturedPageId,
        loadSeq: capturedSeq,
        html: getEditorHtml()
      });
    }, 220);
  }

  // ---------- Markdown 一次性无损迁移为标准 HTML ----------
  marked.setOptions({
    gfm: true,
    breaks: true
  });

  function convertLegacyMarkdownToHtml(md) {
    if (!md || !md.trim()) return '';
    try {
      return marked.parse(md);
    } catch (_) {
      const escaped = md.replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;');
      return '<p>' + escaped.replace(/\n/g, '<br>') + '</p>';
    }
  }

  // ---------- 图片压缩与上传 ----------
  function compressImageFile(file) {
    return new Promise((resolve) => {
      const reader = new FileReader();
      reader.onerror = () => resolve(null);
      reader.onload = () => {
        const rawUrl = reader.result;
        if (typeof rawUrl !== 'string') {
          resolve(null);
          return;
        }
        if (file.type === 'image/gif') {
          resolve(rawUrl);
          return;
        }
        const img = new window.Image();
        img.onerror = () => resolve(rawUrl);
        img.onload = () => {
          const maxWidth = 1600;
          const needResize = img.width > maxWidth;
          if (!needResize && rawUrl.length <= 220 * 1024) {
            resolve(rawUrl);
            return;
          }
          const scale = needResize ? maxWidth / img.width : 1;
          const w = Math.max(1, Math.round(img.width * scale));
          const h = Math.max(1, Math.round(img.height * scale));
          const canvas = document.createElement('canvas');
          canvas.width = w;
          canvas.height = h;
          const ctx = canvas.getContext('2d');
          if (!ctx) {
            resolve(rawUrl);
            return;
          }
          ctx.drawImage(img, 0, 0, w, h);
          const pngUrl = canvas.toDataURL('image/png');
          if (pngUrl.length <= 220 * 1024) {
            resolve(pngUrl);
            return;
          }
          const jpegCanvas = document.createElement('canvas');
          jpegCanvas.width = w;
          jpegCanvas.height = h;
          const jctx = jpegCanvas.getContext('2d');
          if (jctx) {
            jctx.fillStyle = '#0D1117';
            jctx.fillRect(0, 0, w, h);
            jctx.drawImage(img, 0, 0, w, h);
            const jpegUrl = jpegCanvas.toDataURL('image/jpeg', 0.85);
            resolve(jpegUrl.length < pngUrl.length ? jpegUrl : pngUrl);
            return;
          }
          resolve(pngUrl);
        };
        img.src = rawUrl;
      };
      reader.readAsDataURL(file);
    });
  }

  function extFromMime(mime) {
    const m = (mime || '').toLowerCase();
    if (m.includes('jpeg') || m.includes('jpg')) return '.jpg';
    if (m.includes('gif')) return '.gif';
    if (m.includes('webp')) return '.webp';
    if (m.includes('bmp')) return '.bmp';
    return '.png';
  }

  async function handleImageFiles(files) {
    if (!editor || !currentPageId || !files || files.length === 0) return;
    const targetPageId = currentPageId;
    for (let i = 0; i < files.length; i++) {
      const file = files[i];
      if (!file || (file.type && !file.type.startsWith('image/'))) continue;
      const dataUrl = await compressImageFile(file);
      if (!dataUrl) continue;
      const m = /^data:(image\/[a-zA-Z0-9.+-]+);base64,(.+)$/i.exec(dataUrl);
      if (!m) continue;
      const mimeType = m[1];
      const base64 = m[2];
      const imageId = 'img_' + Date.now() + '_' + Math.random().toString(36).slice(2, 8) + extFromMime(mimeType);
      const safeAlt = (file.name || 'image').replace(/[\[\]\r\n]/g, '').trim() || 'image';
      postToHost({
        type: 'saveImage',
        pageId: targetPageId,
        imageId,
        mimeType,
        base64,
        alt: safeAlt
      });
    }
  }

  // ---------- 搜索高亮（CSS Highlight API，零 DOM 侵入） ----------
  function clearSearchHighlight() {
    if (window.CSS && CSS.highlights) {
      CSS.highlights.delete('sinnote-find-all');
      CSS.highlights.delete('sinnote-find-active');
    }
  }

  function highlightSearch(query, targetOccurrenceIndex) {
    clearSearchHighlight();
    if (!query || !query.trim() || !window.CSS || !CSS.highlights) return;
    const root = editorHost && editorHost.querySelector('.ProseMirror');
    if (!root) return;
    const q = query.trim().toLowerCase();
    const ranges = [];
    const walker = document.createTreeWalker(root, NodeFilter.SHOW_TEXT, {
      acceptNode(node) {
        if (!node.nodeValue || !node.parentElement) return NodeFilter.FILTER_REJECT;
        const style = window.getComputedStyle(node.parentElement);
        if (style.display === 'none' || style.visibility === 'hidden') return NodeFilter.FILTER_REJECT;
        return NodeFilter.FILTER_ACCEPT;
      }
    });

    let node;
    while ((node = walker.nextNode())) {
      const text = node.nodeValue.toLowerCase();
      let start = 0;
      while (true) {
        const idx = text.indexOf(q, start);
        if (idx < 0) break;
        const range = document.createRange();
        range.setStart(node, idx);
        range.setEnd(node, idx + q.length);
        ranges.push(range);
        start = idx + Math.max(1, q.length);
      }
    }

    if (ranges.length === 0) return;
    CSS.highlights.set('sinnote-find-all', new Highlight(...ranges));
    const activeIdx = Math.min(Math.max(0, targetOccurrenceIndex || 0), ranges.length - 1);
    const activeRange = ranges[activeIdx];
    CSS.highlights.set('sinnote-find-active', new Highlight(activeRange));

    const rect = activeRange.getBoundingClientRect();
    if (rect && (rect.width > 0 || rect.height > 0)) {
      const scrollEl = document.getElementById('editor-scroll');
      if (scrollEl && scrollEl.scrollHeight > scrollEl.clientHeight) {
        const cRect = scrollEl.getBoundingClientRect();
        const delta = rect.top - cRect.top - cRect.height / 2;
        scrollEl.scrollBy({ top: delta, behavior: 'smooth' });
      } else if (activeRange.startContainer.parentElement) {
        activeRange.startContainer.parentElement.scrollIntoView({ behavior: 'smooth', block: 'center' });
      }
    }
  }

  // ---------- 浮层与工具栏状态同步 ----------
  function closeAllPopovers() {
    if (colorPopover) colorPopover.hidden = true;
    if (fontPopover) fontPopover.hidden = true;
    if (textPalette) textPalette.hidden = true;
    activePaletteKind = null;
  }

  function hideSelectionBar() {
    if (selectionBar) selectionBar.hidden = true;
  }

  function positionPopoverUnder(popEl, anchorEl) {
    if (!popEl || !anchorEl) return;
    const rect = anchorEl.getBoundingClientRect();
    popEl.hidden = false;
    const popRect = popEl.getBoundingClientRect();
    let left = rect.left;
    const maxLeft = Math.max(8, window.innerWidth - popRect.width - 12);
    left = Math.min(Math.max(8, left), maxLeft);
    let top = Math.round(rect.bottom + 6);
    if (top + popRect.height > window.innerHeight - 8) {
      top = Math.max(8, Math.round(rect.top - popRect.height - 6));
    }
    popEl.style.left = Math.round(left) + 'px';
    popEl.style.top = top + 'px';
  }

  function updateToolbarActiveStates() {
    if (!editor) return;
    if (headingSelect) {
      if (editor.isActive('heading', { level: 1 })) headingSelect.value = '1';
      else if (editor.isActive('heading', { level: 2 })) headingSelect.value = '2';
      else if (editor.isActive('heading', { level: 3 })) headingSelect.value = '3';
      else headingSelect.value = '0';
    }

    const activeMap = {
      bold: editor.isActive('bold'),
      italic: editor.isActive('italic'),
      underline: editor.isActive('underline'),
      strike: editor.isActive('strike'),
      code: editor.isActive('code'),
      bulletList: editor.isActive('bulletList'),
      orderedList: editor.isActive('orderedList'),
      taskList: editor.isActive('taskList'),
      blockquote: editor.isActive('blockquote'),
      codeBlock: editor.isActive('codeBlock'),
      alignLeft: editor.isActive({ textAlign: 'left' }),
      alignCenter: editor.isActive({ textAlign: 'center' }),
      alignRight: editor.isActive({ textAlign: 'right' })
    };

    if (toolbarEl) {
      toolbarEl.querySelectorAll('button[data-cmd]').forEach((btn) => {
        const cmd = btn.getAttribute('data-cmd');
        if (cmd && cmd in activeMap) {
          btn.classList.toggle('is-active', Boolean(activeMap[cmd]));
        }
      });
    }

    const inTable = editor.isActive('table');
    if (tableBar) {
      tableBar.hidden = !inTable;
      if (inTable) {
        const sel = window.getSelection();
        let node = sel && sel.anchorNode;
        if (node && node.nodeType === 3) node = node.parentElement;
        const tbl = node && node.closest ? node.closest('table') : null;
        if (tbl && tableDim) {
          const rows = tbl.rows.length;
          const cols = rows > 0 ? tbl.rows[0].cells.length : 0;
          tableDim.textContent = rows + ' × ' + cols;
        }
      }
    }
  }

  function updateSelectionBar() {
    if (!editor || !selectionBar) return;
    const { from, to, empty } = editor.state.selection;
    if (empty || from === to || editor.isActive('codeBlock') || editor.isActive('image')) {
      hideSelectionBar();
      return;
    }

    const sel = window.getSelection();
    if (!sel || sel.rangeCount === 0 || !sel.toString().trim()) {
      hideSelectionBar();
      return;
    }

    const rect = sel.getRangeAt(0).getBoundingClientRect();
    if (!rect || (rect.width === 0 && rect.height === 0)) {
      hideSelectionBar();
      return;
    }

    selectionBar.hidden = false;
    const barRect = selectionBar.getBoundingClientRect();
    const minTop = (tableBar && !tableBar.hidden ? tableBar.getBoundingClientRect().bottom : toolbarEl.getBoundingClientRect().bottom) + 6;
    let top = rect.top - barRect.height - 8;
    let left = rect.left + (rect.width - barRect.width) / 2;
    const maxLeft = Math.max(8, window.innerWidth - barRect.width - 12);
    left = Math.min(Math.max(8, left), maxLeft);
    if (top < minTop) {
      top = Math.min(window.innerHeight - barRect.height - 10, rect.bottom + 8);
    }
    selectionBar.style.top = Math.round(top) + 'px';
    selectionBar.style.left = Math.round(left) + 'px';
  }

  function applyHighlight(bg, fg) {
    if (!editor) return;
    if (!bg) {
      editor.chain().focus().unsetHighlight().unsetColor().run();
    } else {
      editor.chain().focus().setHighlight({ color: bg }).setColor(fg || pickContrastForeground(bg)).run();
    }
    hideSelectionBar();
  }

  function applyTextColor(hex) {
    if (!editor) return;
    if (!hex) {
      editor.chain().focus().unsetColor().run();
    } else {
      editor.chain().focus().setColor(hex).run();
    }
    hideSelectionBar();
  }

  function openTextPalette(kind, anchorEl) {
    if (!textPalette || !textPaletteGrid) return;
    const wasSame = !textPalette.hidden && activePaletteKind === kind;
    closeAllPopovers();
    if (wasSame) return;

    activePaletteKind = kind;
    textPaletteTitle.textContent = kind === 'highlight' ? '文本突出显示颜色（高亮）' : '字体颜色';
    textPaletteGrid.innerHTML = '';

    if (kind === 'highlight') {
      HIGHLIGHT_COLOR_PRESETS.forEach((p) => {
        const btn = document.createElement('button');
        btn.type = 'button';
        btn.className = 'sinnote-swatch-btn';
        btn.style.backgroundColor = p.bg;
        btn.title = p.name;
        btn.addEventListener('mousedown', (e) => {
          e.preventDefault();
          e.stopPropagation();
          currentHighlight = p;
          syncToolbarSwatches();
          applyHighlight(p.bg, p.fg);
          textPalette.hidden = true;
        });
        textPaletteGrid.appendChild(btn);
      });
    } else {
      TEXT_COLOR_PRESETS.forEach((p) => {
        const btn = document.createElement('button');
        btn.type = 'button';
        btn.className = 'sinnote-swatch-btn';
        btn.style.backgroundColor = p.hex;
        btn.title = p.name;
        btn.addEventListener('mousedown', (e) => {
          e.preventDefault();
          e.stopPropagation();
          currentTextColor = p.hex;
          syncToolbarSwatches();
          applyTextColor(p.hex);
          textPalette.hidden = true;
        });
        textPaletteGrid.appendChild(btn);
      });
    }

    positionPopoverUnder(textPalette, anchorEl);
  }

  function commitTableColors() {
    applyTableColors({
      headerBg: currentHeaderBg,
      firstColBg: currentFirstColBg,
      cellBg: currentCellBg
    });
    postToHost({
      type: 'tableColorsChanged',
      pageId: currentPageId,
      headerBg: currentHeaderBg,
      firstColBg: currentFirstColBg,
      cellBg: currentCellBg
    });
  }

  function applyColorHexForTarget(hex) {
    const norm = normalizeHexOrNull(hex);
    if (!norm) return false;
    if (activeColorTarget === 'firstCol') currentFirstColBg = norm;
    else if (activeColorTarget === 'cell') currentCellBg = norm;
    else currentHeaderBg = norm;
    commitTableColors();
    return true;
  }

  function openColorPopover(targetKey, anchorBtn) {
    const wasSame = !colorPopover.hidden && activeColorTarget === targetKey;
    closeAllPopovers();
    if (wasSame) return;

    activeColorTarget = targetKey;
    colorPopTitle.textContent = targetKey === 'firstCol'
      ? '选择第一列背景色'
      : targetKey === 'cell'
        ? '选择其余正文单元格背景色'
        : '选择第一行（表头）背景色';

    colorHexInput.value = targetKey === 'firstCol'
      ? currentFirstColBg
      : targetKey === 'cell'
        ? currentCellBg
        : currentHeaderBg;

    const presets = targetKey === 'cell' ? CELL_COLOR_PRESETS : HEADER_COLOR_PRESETS;
    colorPopSwatches.innerHTML = '';
    presets.forEach((p) => {
      const btn = document.createElement('button');
      btn.type = 'button';
      btn.className = 'sinnote-swatch-btn';
      btn.style.backgroundColor = p.hex;
      btn.title = p.name + ' (' + p.hex + ')';
      btn.addEventListener('click', () => {
        applyColorHexForTarget(p.hex);
        colorPopover.hidden = true;
      });
      colorPopSwatches.appendChild(btn);
    });

    positionPopoverUnder(colorPopover, anchorBtn);
  }

  function renderSystemFontList(filterText) {
    if (!fontPopList) return;
    const q = (filterText || '').trim().toLowerCase();
    fontPopList.innerHTML = '';
    const allItems = [{ name: '微软雅黑（默认）', css: DEFAULT_FONT_FAMILY }].concat(
      systemFonts.filter((f) => f.css.toLowerCase() !== DEFAULT_FONT_FAMILY.toLowerCase())
    );
    const filtered = q
      ? allItems.filter((f) => f.name.toLowerCase().includes(q) || f.css.toLowerCase().includes(q))
      : allItems;

    if (fontPopCount) fontPopCount.textContent = filtered.length + ' 种';
    if (filtered.length === 0) {
      const empty = document.createElement('div');
      empty.className = 'sinnote-pop-hint';
      empty.style.padding = '12px 6px';
      empty.textContent = '未找到匹配的系统字体';
      fontPopList.appendChild(empty);
      return;
    }

    const frag = document.createDocumentFragment();
    filtered.forEach((p) => {
      const item = document.createElement('button');
      item.type = 'button';
      item.className = 'sinnote-font-item';
      const isActive = currentFontFamily.toLowerCase() === p.css.toLowerCase()
        || currentFontFamily.split(',')[0].replace(/["']/g, '').trim().toLowerCase() === p.name.replace('（默认）', '').toLowerCase();
      if (isActive && !fontPopoverHasSelection) item.classList.add('is-active');
      item.style.fontFamily = p.css;
      item.textContent = p.name;
      item.title = p.name;
      item.addEventListener('click', () => {
        if (fontPopoverHasSelection && editor) {
          editor.chain().focus().setFontFamily(p.css).run();
        } else {
          applyTypography({ fontFamily: p.css });
          postToHost({ type: 'fontFamilyChanged', fontFamily: p.css });
        }
        fontPopover.hidden = true;
      });
      frag.appendChild(item);
    });
    fontPopList.appendChild(frag);
  }

  function openFontPopover(anchorBtn) {
    const wasOpen = !fontPopover.hidden;
    closeAllPopovers();
    if (wasOpen) return;

    fontPopoverHasSelection = Boolean(editor && !editor.state.selection.empty);
    if (fontPopTitle) {
      fontPopTitle.textContent = fontPopoverHasSelection
        ? '修改选中文字字体（仅局部生效）'
        : '正文字体格式（未选中，改默认字体）';
    }
    if (fontSearchInput) fontSearchInput.value = '';
    renderSystemFontList('');
    syncFontToolbarLabel();
    positionPopoverUnder(fontPopover, anchorBtn);
    if (fontSearchInput) setTimeout(() => fontSearchInput.focus(), 10);
  }

  // ---------- 加载页面与重置撤销栈 ----------
  function resetUndoHistory() {
    if (!editor || !editor.view) return;
    const newState = EditorState.create({
      doc: editor.state.doc,
      plugins: editor.state.plugins
    });
    editor.view.updateState(newState);
  }

  function applyLoadPayload(payload) {
    if (!payload || !editor) return;

    const nextPageId = payload.pageId || null;
    if ((isPageDirty || changeTimer) && currentPageId && currentPageId !== nextPageId && !isProgrammatic) {
      emitContentChangedImmediate(true);
    }
    if (changeTimer) {
      clearTimeout(changeTimer);
      changeTimer = null;
    }
    isPageDirty = false;
    const nextSeq = typeof payload.loadSeq === 'number' ? payload.loadSeq : (currentLoadSeq + 1);

    let nextHtml = '';
    if (typeof payload.html === 'string' && payload.html.length > 0) {
      nextHtml = payload.html;
    } else if (typeof payload.markdown === 'string' && payload.markdown.length > 0) {
      nextHtml = convertLegacyMarkdownToHtml(payload.markdown);
    }

    const pageChanged = currentPageId !== nextPageId;
    const shouldReload = Boolean(payload.force) || pageChanged || getEditorHtml() !== nextHtml;

    currentPageId = nextPageId;
    currentLoadSeq = nextSeq;
    try { applyTableColors(payload.colors); } catch (_) {}
    try { applyTypography(payload.typography); } catch (_) {}
    closeAllPopovers();
    hideSelectionBar();

    if (shouldReload) {
      isProgrammatic = true;
      clearSearchHighlight();
      try {
        editor.commands.setContent(nextHtml, false);
        resetUndoHistory();
      } finally {
        requestAnimationFrame(() => {
          if (currentLoadSeq !== nextSeq) return;
          isProgrammatic = false;
          isPageDirty = false;
          updateToolbarActiveStates();
          postToHost({ type: 'pageLoaded', pageId: currentPageId, loadSeq: currentLoadSeq });
        });
      }
    } else {
      updateToolbarActiveStates();
      postToHost({ type: 'pageLoaded', pageId: currentPageId, loadSeq: currentLoadSeq });
    }
  }

  // ---------- 初始化 TipTap 编辑器 ----------
  editor = new Editor({
    element: editorHost,
    extensions: [
      StarterKit.configure({
        heading: { levels: [1, 2, 3] }
      }),
      Underline,
      TextStyle,
      Color,
      FontFamily,
      Highlight.configure({ multicolor: true }),
      TextAlign.configure({ types: ['heading', 'paragraph'] }),
      TaskList,
      TaskItem.configure({ nested: true }),
      Link.configure({
        openOnClick: false,
        autolink: true,
        HTMLAttributes: { rel: 'noopener noreferrer' }
      }),
      Table.configure({
        resizable: false,
        HTMLAttributes: { class: 'sinnote-table' }
      }),
      TableRow,
      TableHeader,
      TableCell,
      Image.configure({
        inline: true,
        allowBase64: true
      }),
      Placeholder.configure({
        placeholder: '开始输入内容（支持 Word 风格排版、表格、Ctrl+V 粘贴截图、Ctrl+Z 撤销、Ctrl+F/E 查找）…'
      })
    ],
    content: '',
    editorProps: {
      attributes: {
        class: 'sinnote-prosemirror',
        spellcheck: 'false'
      },
      handlePaste(view, event) {
        const dt = event.clipboardData;
        if (!dt) return false;

        // 1) 图片文件粘贴
        if (dt.files && dt.files.length > 0) {
          const imgFiles = Array.from(dt.files).filter((f) => f.type && f.type.startsWith('image/'));
          if (imgFiles.length > 0) {
            event.preventDefault();
            handleImageFiles(imgFiles);
            return true;
          }
        }

        // 2) 纯文本 TSV 粘贴进表格单元格：自动转为 HTML 表格让 ProseMirror 原生按行列展开
        const html = dt.getData('text/html') || '';
        const plain = dt.getData('text/plain') || '';
        if (!html && plain.includes('\t')) {
          const normalized = plain.replace(/\r\n/g, '\n').replace(/\r/g, '\n').replace(/\n+$/g, '');
          const rows = normalized.split('\n').map((line) => line.split('\t'));
          if (rows.length > 1 || (rows[0] && rows[0].length > 1)) {
            const esc = (s) => s.replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;');
            const tableHtml = '<table><tbody>' + rows.map((r) =>
              '<tr>' + r.map((c) => '<td><p>' + esc(c) + '</p></td>').join('') + '</tr>'
            ).join('') + '</tbody></table>';
            event.preventDefault();
            editor.chain().focus().insertContent(tableHtml).run();
            return true;
          }
        }

        return false;
      },
      handleDrop(view, event) {
        const dt = event.dataTransfer;
        if (dt && dt.files && dt.files.length > 0) {
          const imgFiles = Array.from(dt.files).filter((f) => f.type && f.type.startsWith('image/'));
          if (imgFiles.length > 0) {
            event.preventDefault();
            handleImageFiles(imgFiles);
            return true;
          }
        }
        return false;
      }
    },
    onUpdate() {
      if (isProgrammatic) return;
      clearSearchHighlight();
      scheduleContentChanged();
      updateToolbarActiveStates();
    },
    onSelectionUpdate() {
      updateToolbarActiveStates();
      setTimeout(updateSelectionBar, 10);
    },
    onFocus() {
      postToHost({ type: 'editorFocused' });
    },
    onBlur() {
      emitContentChangedImmediate(true);
    }
  });

  // ---------- 绑定顶部 Word 风格工具栏 ----------
  if (headingSelect) {
    headingSelect.addEventListener('change', () => {
      const val = parseInt(headingSelect.value, 10);
      if (val >= 1 && val <= 3) {
        editor.chain().focus().toggleHeading({ level: val }).run();
      } else {
        editor.chain().focus().setParagraph().run();
      }
      updateToolbarActiveStates();
    });
  }

  if (toolbarEl) {
    toolbarEl.addEventListener('mousedown', (e) => {
      if (e.target && e.target.closest && e.target.closest('select')) return;
      e.preventDefault();
    });

    toolbarEl.addEventListener('click', (e) => {
      const btn = e.target && e.target.closest ? e.target.closest('button[data-cmd]') : null;
      if (!btn) return;
      const cmd = btn.getAttribute('data-cmd');
      switch (cmd) {
        case 'bold': editor.chain().focus().toggleBold().run(); break;
        case 'italic': editor.chain().focus().toggleItalic().run(); break;
        case 'underline': editor.chain().focus().toggleUnderline().run(); break;
        case 'strike': editor.chain().focus().toggleStrike().run(); break;
        case 'code': editor.chain().focus().toggleCode().run(); break;
        case 'highlightApply': applyHighlight(currentHighlight.bg, currentHighlight.fg); break;
        case 'highlightMenu': openTextPalette('highlight', btn); break;
        case 'colorApply': applyTextColor(currentTextColor); break;
        case 'colorMenu': openTextPalette('color', btn); break;
        case 'bulletList': editor.chain().focus().toggleBulletList().run(); break;
        case 'orderedList': editor.chain().focus().toggleOrderedList().run(); break;
        case 'taskList': editor.chain().focus().toggleTaskList().run(); break;
        case 'blockquote': editor.chain().focus().toggleBlockquote().run(); break;
        case 'codeBlock': editor.chain().focus().toggleCodeBlock().run(); break;
        case 'alignLeft': editor.chain().focus().setTextAlign('left').run(); break;
        case 'alignCenter': editor.chain().focus().setTextAlign('center').run(); break;
        case 'alignRight': editor.chain().focus().setTextAlign('right').run(); break;
        case 'table': editor.chain().focus().insertTable({ rows: 3, cols: 3, withHeaderRow: true }).run(); break;
        case 'link': {
          const prev = editor.getAttributes('link').href || '';
          const url = window.prompt('输入超链接地址（留空则移除链接）：', prev || 'https://');
          if (url === null) break;
          if (!url.trim()) {
            editor.chain().focus().extendMarkRange('link').unsetLink().run();
          } else {
            editor.chain().focus().extendMarkRange('link').setLink({ href: url.trim() }).run();
          }
          break;
        }
        case 'image':
          if (imageFileInput) {
            imageFileInput.value = '';
            imageFileInput.click();
          }
          break;
        case 'undo': editor.chain().focus().undo().run(); break;
        case 'redo': editor.chain().focus().redo().run(); break;
        case 'tblHeaderColor': openColorPopover('header', btn); break;
        case 'tblFirstColColor': openColorPopover('firstCol', btn); break;
        case 'tblCellColor': openColorPopover('cell', btn); break;
        case 'fontMenu': openFontPopover(btn); break;
      }
      updateToolbarActiveStates();
    });
  }

  if (imageFileInput) {
    imageFileInput.addEventListener('change', () => {
      if (imageFileInput.files && imageFileInput.files.length > 0) {
        handleImageFiles(imageFileInput.files);
      }
    });
  }

  // ---------- 表格上下文操作条 ----------
  if (tableBar) {
    tableBar.addEventListener('mousedown', (e) => {
      e.preventDefault();
      e.stopPropagation();
    });
    tableBar.addEventListener('click', (e) => {
      const btn = e.target && e.target.closest ? e.target.closest('button[data-act]') : null;
      if (!btn) return;
      const act = btn.getAttribute('data-act');
      const chain = editor.chain().focus();
      switch (act) {
        case 'rowAbove': chain.addRowBefore().run(); break;
        case 'rowBelow': chain.addRowAfter().run(); break;
        case 'delRow': chain.deleteRow().run(); break;
        case 'colLeft': chain.addColumnBefore().run(); break;
        case 'colRight': chain.addColumnAfter().run(); break;
        case 'delCol': chain.deleteColumn().run(); break;
        case 'delTable': chain.deleteTable().run(); break;
      }
      updateToolbarActiveStates();
    });
  }

  // ---------- 选中文本浮动格式条 ----------
  if (selectionBar) {
    selectionBar.addEventListener('mousedown', (e) => {
      e.preventDefault();
      e.stopPropagation();
    });
    selectionBar.addEventListener('click', (e) => {
      const btn = e.target && e.target.closest ? e.target.closest('button[data-sel]') : null;
      if (!btn) return;
      const act = btn.getAttribute('data-sel');
      switch (act) {
        case 'hlApply': applyHighlight(currentHighlight.bg, currentHighlight.fg); break;
        case 'hlMenu': openTextPalette('highlight', btn); break;
        case 'fgApply': applyTextColor(currentTextColor); break;
        case 'fgMenu': openTextPalette('color', btn); break;
        case 'alignLeft': editor.chain().focus().setTextAlign('left').run(); hideSelectionBar(); break;
        case 'alignCenter': editor.chain().focus().setTextAlign('center').run(); hideSelectionBar(); break;
        case 'alignRight': editor.chain().focus().setTextAlign('right').run(); hideSelectionBar(); break;
      }
    });
  }

  // ---------- 浮层按钮事件 ----------
  if (textPalette) {
    textPalette.addEventListener('mousedown', (e) => {
      e.preventDefault();
      e.stopPropagation();
    });
  }
  if (textPaletteClear) {
    textPaletteClear.addEventListener('mousedown', (e) => {
      e.preventDefault();
      e.stopPropagation();
      if (activePaletteKind === 'highlight') applyHighlight(null, null);
      else applyTextColor(null);
      textPalette.hidden = true;
    });
  }
  if (fontSearchInput) {
    fontSearchInput.addEventListener('input', () => renderSystemFontList(fontSearchInput.value));
  }
  if (colorHexApplyBtn) {
    colorHexApplyBtn.addEventListener('click', () => {
      if (applyColorHexForTarget(colorHexInput.value)) colorPopover.hidden = true;
    });
  }
  if (colorHexInput) {
    colorHexInput.addEventListener('keydown', (e) => {
      if (e.key === 'Enter') {
        e.preventDefault();
        if (applyColorHexForTarget(colorHexInput.value)) colorPopover.hidden = true;
      }
    });
  }
  if (colorResetBtn) {
    colorResetBtn.addEventListener('click', () => {
      currentHeaderBg = DEFAULT_HEADER_BG;
      currentFirstColBg = DEFAULT_FIRSTCOL_BG;
      currentCellBg = DEFAULT_CELL_BG;
      commitTableColors();
      colorPopover.hidden = true;
    });
  }
  if (zoomResetBtn) {
    zoomResetBtn.addEventListener('click', () => {
      setCanvasZoom(100, true, true);
      fontPopover.hidden = true;
    });
  }
  if (fontResetBtn) {
    fontResetBtn.addEventListener('click', () => {
      applyTypography({ fontFamily: DEFAULT_FONT_FAMILY, zoomPercent: 100 });
      postToHost({ type: 'fontFamilyChanged', fontFamily: DEFAULT_FONT_FAMILY });
      postToHost({ type: 'zoomChanged', zoom: 100 });
      fontPopover.hidden = true;
    });
  }

  // ---------- 图片双击大图预览 + 超链接 Ctrl+点击 ----------
  document.addEventListener('dblclick', (e) => {
    const target = e.target;
    if (target && target.tagName === 'IMG' && target.closest('.ProseMirror') && lightbox && lightboxImg) {
      e.preventDefault();
      lightboxImg.src = target.src;
      lightbox.hidden = false;
    }
  }, true);

  if (lightbox) {
    lightbox.addEventListener('click', () => {
      lightbox.hidden = true;
      if (lightboxImg) lightboxImg.src = '';
    });
  }

  document.addEventListener('click', (e) => {
    const link = e.target && e.target.closest ? e.target.closest('.ProseMirror a[href]') : null;
    if (link && e.ctrlKey) {
      const href = link.getAttribute('href') || '';
      if (/^https?:\/\//i.test(href)) {
        e.preventDefault();
        postToHost({ type: 'openLink', url: href });
      }
    }
  }, true);

  // 点击空白处收起浮层
  document.addEventListener('mousedown', (e) => {
    postToHost({ type: 'editorFocused' });
    const target = e.target;
    const inPop = (colorPopover && colorPopover.contains(target))
      || (fontPopover && fontPopover.contains(target))
      || (textPalette && textPalette.contains(target))
      || (selectionBar && selectionBar.contains(target))
      || (toolbarEl && toolbarEl.contains(target));
    if (!inPop) {
      closeAllPopovers();
    }
  }, true);

  // ---------- 快捷键 & Ctrl+滚轮缩放 ----------
  window.addEventListener('wheel', (e) => {
    if (e.ctrlKey) {
      e.preventDefault();
      e.stopPropagation();
      if (e.deltaY === 0) return;
      setCanvasZoom(currentZoomPercent + (e.deltaY < 0 ? 10 : -10), true, true);
    }
  }, { passive: false, capture: true });

  document.addEventListener('keydown', (e) => {
    if (e.key === 'Escape') {
      if (lightbox && !lightbox.hidden) {
        e.preventDefault();
        lightbox.hidden = true;
        if (lightboxImg) lightboxImg.src = '';
        return;
      }
      if ((colorPopover && !colorPopover.hidden) || (fontPopover && !fontPopover.hidden) || (textPalette && !textPalette.hidden)) {
        e.preventDefault();
        closeAllPopovers();
        return;
      }
    }

    if (e.ctrlKey && e.altKey && (e.key || '').toUpperCase() === 'H') {
      if (editor && !editor.state.selection.empty) {
        e.preventDefault();
        e.stopPropagation();
        applyHighlight(currentHighlight.bg, currentHighlight.fg);
        return;
      }
    }

    if (e.ctrlKey && !e.altKey) {
      const k = (e.key || '').toUpperCase();
      if (k === 'F' || k === 'E') {
        e.preventDefault();
        e.stopPropagation();
        closeAllPopovers();
        postToHost({ type: 'shortcut', key: k });
        return;
      }
      if (k === 'S') {
        e.preventDefault();
        e.stopPropagation();
        emitContentChangedImmediate();
        postToHost({ type: 'shortcut', key: 'S' });
        return;
      }
      if (e.key === '0' || e.code === 'Numpad0') {
        e.preventDefault();
        setCanvasZoom(100, true, true);
        return;
      }
      if (e.key === '=' || e.key === '+' || e.code === 'NumpadAdd') {
        e.preventDefault();
        setCanvasZoom(currentZoomPercent + 10, true, true);
        return;
      }
      if (e.key === '-' || e.key === '_' || e.code === 'NumpadSubtract') {
        e.preventDefault();
        setCanvasZoom(currentZoomPercent - 10, true, true);
        return;
      }
    }
  }, true);

  // ---------- 暴露给 C# 宿主的 API ----------
  window.sinNoteApi = {
    loadPage: applyLoadPayload,
    setTableColors: applyTableColors,
    setTypography: applyTypography,
    setSystemFonts(list) {
      if (Array.isArray(list) && list.length > 0) {
        systemFonts = list.filter((f) => f && typeof f.name === 'string' && typeof f.css === 'string');
      }
    },
    insertTable() {
      if (!editor) return;
      editor.chain().focus().insertTable({ rows: 3, cols: 3, withHeaderRow: true }).run();
      emitContentChangedImmediate();
    },
    insertHtml(html) {
      if (!editor || typeof html !== 'string' || !html) return;
      editor.chain().focus().insertContent(html).run();
      emitContentChangedImmediate();
    },
    insertMarkdown(snippet) {
      if (!editor || typeof snippet !== 'string' || !snippet) return;
      editor.chain().focus().insertContent(convertLegacyMarkdownToHtml(snippet)).run();
      emitContentChangedImmediate();
    },
    insertImageUrl(alt, url, expectedPageId) {
      if (!editor || !url) return;
      if (expectedPageId && currentPageId && expectedPageId !== currentPageId) return;
      const safeAlt = (alt || 'image').replace(/[\[\]\r\n]/g, '').trim() || 'image';
      editor.chain().focus().setImage({ src: url, alt: safeAlt }).run();
      emitContentChangedImmediate();
    },
    highlightSearch,
    clearSearchHighlight,
    focusEditor() {
      if (editor) editor.commands.focus();
    },
    flush() {
      emitContentChangedImmediate(true);
    },
    flushAndGet() {
      if (!editor || !currentPageId || isProgrammatic) {
        return { pageId: currentPageId, html: null, dirty: false };
      }
      const hadPending = Boolean(isPageDirty || changeTimer);
      if (changeTimer) {
        clearTimeout(changeTimer);
        changeTimer = null;
      }
      if (!hadPending) {
        return { pageId: currentPageId, html: null, dirty: false };
      }
      isPageDirty = false;
      return { pageId: currentPageId, html: getEditorHtml(), dirty: true };
    }
  };

  syncToolbarSwatches();
  syncFontToolbarLabel();
  postToHost({ type: 'ready' });
})();
