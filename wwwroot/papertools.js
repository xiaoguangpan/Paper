/* ==========================================================================
   计算稿纸 · 稿纸工具（papertools.js）
   --------------------------------------------------------------------------
   · 纯 JavaScript（ES5 风格：只用 var 与 function），零依赖
   · 加载顺序：最后（... → menu.js → history.js → papertools.js）
   · 职责：
       1) 锁定稿纸按钮（锁定后算式只读、备注不可编辑、符号不可插入）
       2) 修改稿纸名称（应用内浮层输入框）
       3) 复制稿纸为图片：用 canvas 重绘当前稿纸 → PNG → 宿主写入剪贴板
       4) 底栏稿纸名称 / 锁定按钮外观的刷新（refreshAll）
   ========================================================================== */

(function (root) {
  'use strict';

  var doc = root.document || null;
  var Host = root.Host || null;
  var App = root.App || null;
  var hostReady = !!(Host && Host.isAvailable && Host.isAvailable());

  var lockBtn = null;
  var renameBtn = null;
  var copyBtn = null;
  var renameCard = null;
  var renameOverlay = null;
  var renameInput = null;
  var renameOk = null;
  var renameCancel = null;
  var renameOpen = false;

  var exportBtn = null;
  var exportCard = null;
  var exportOptions = [];

  function t(key, fallback) {
    return (root.I18n && root.I18n.t)
      ? root.I18n.t(key, fallback)
      : ((fallback === undefined) ? key : fallback);
  }

  function panel() {
    if (root.Notepad && root.Notepad.isOpen && root.Notepad.isOpen()) return root.Notepad;
    return root.HistoryPanel || null;
  }

  function refreshName() {
    if (root.Persist && root.Persist.refreshName) root.Persist.refreshName();
  }

  function refreshLock() {
    if (!lockBtn) return;
    var hp = panel();
    var locked = !!(hp && hp.isLocked && hp.isLocked());

    if (locked) {
      lockBtn.classList.add('is-locked');
      lockBtn.setAttribute('aria-pressed', 'true');
      lockBtn.setAttribute('data-tip', t('tool.unlock', '解锁稿纸'));
    } else {
      lockBtn.classList.remove('is-locked');
      lockBtn.setAttribute('aria-pressed', 'false');
      lockBtn.setAttribute('data-tip', t('tool.lock', '锁定稿纸'));
    }

    /* 动态文案接管 data-tip：清掉静态标注，避免语言切换时被覆写 */
    if (lockBtn.removeAttribute) lockBtn.removeAttribute('data-i18n-tip');
  }

  function refreshAll() {
    refreshName();
    refreshLock();
    if (renameInput) {
      renameInput.setAttribute('placeholder', t('rename.placeholder', '输入稿纸名称'));
    }
  }

  /* ── 锁定 ───────────────────────────────────────────────────────────── */

  function onLockClick() {
    var hp = panel();
    if (!hp || !hp.setLocked) return;
    hp.setLocked(!hp.isLocked());
    refreshLock();
  }

  /* ── 修改稿纸名称 ───────────────────────────────────────────────────── */

  function openRename() {
    if (!renameOverlay || !renameCard) return;
    var hp = panel();
    /* 预填当前稿纸名称（未命名时预填默认的时间名称） */
    renameInput.value = (hp && hp.getDisplayName) ? hp.getDisplayName() : '';
    renameOverlay.hidden = false;
    renameOpen = true;
    try {
      renameInput.focus();
      renameInput.select();
    } catch (e) { /* 忽略 */ }
  }

  function closeRename() {
    if (!renameOverlay) return;
    renameOverlay.hidden = true;
    renameOpen = false;
  }

  function commitRename() {
    var hp = panel();
    if (hp && hp.setName) hp.setName(renameInput.value);
    refreshName();
    closeRename();
    if (App && App.focusLastRow) {
      try { App.focusLastRow(); } catch (e) { /* 忽略 */ }
    }
  }

  /* ── 复制为图片 ─────────────────────────────────────────────────────── */

  function roundRect(ctx, x, y, w, h, r) {
    ctx.beginPath();
    ctx.moveTo(x + r, y);
    ctx.arcTo(x + w, y, x + w, y + h, r);
    ctx.arcTo(x + w, y + h, x, y + h, r);
    ctx.arcTo(x, y + h, x, y, r);
    ctx.arcTo(x, y, x + w, y, r);
    ctx.closePath();
  }

  function wrapLines(ctx, text, maxWidth) {
    var lines = [];
    var cur = '';
    var str = String(text === null || text === undefined ? '' : text);
    for (var i = 0; i < str.length; i++) {
      var ch = str.charAt(i);
      if (ch === '\n') {
        lines.push(cur);
        cur = '';
        continue;
      }
      if (cur !== '' && ctx.measureText(cur + ch).width > maxWidth) {
        lines.push(cur);
        cur = ch;
      } else {
        cur += ch;
      }
    }
    lines.push(cur);
    return lines;
  }

  var UI_FONT = '"Segoe UI", "Microsoft YaHei UI", "Microsoft YaHei", sans-serif';
  var DIGIT_FONT = '"Bahnschrift", "Segoe UI", "Microsoft YaHei UI", "Microsoft YaHei", sans-serif';
  var FOOTER_TEXT = 'AMR方案计算稿纸';

  function drawPaperToCanvas(rows, footerText) {
    var W = 760;
    var sideMargin = 12;      /* 左右白边（对齐参考的复制图片） */
    var padX = 26;            /* 行内左右留白 */
    var footerH = 38;         /* 底部标题区高度 */
    var rowX = sideMargin;
    var rowW = W - sideMargin * 2;
    var textW = rowW - padX * 2;
    var dpr = Math.max(1, Math.min(2, root.devicePixelRatio || 1));

    var measure = doc.createElement('canvas').getContext('2d');
    var exprFont = '22px ' + DIGIT_FONT;
    var resFont = '27px ' + DIGIT_FONT;
    var noteFont = '12px ' + UI_FONT;
    var footerFont = '13px ' + UI_FONT;

    measure.font = exprFont;

    var layout = [];
    var contentH = 0;
    for (var i = 0; i < rows.length; i++) {
      var lines = wrapLines(measure, rows[i].expr || '', textW);
      var h = 10 + lines.length * 29 + 4 + 36 + 8;
      layout.push({ lines: lines, h: h });
      contentH += h;
    }
    if (contentH === 0) contentH = 80;

    var totalH = contentH + footerH;

    var canvas = doc.createElement('canvas');
    canvas.width = W * dpr;
    canvas.height = totalH * dpr;
    var ctx = canvas.getContext('2d');
    ctx.scale(dpr, dpr);
    ctx.textBaseline = 'alphabetic';

    /* 白色底（四周留白 + 底部标题区） */
    ctx.fillStyle = '#ffffff';
    ctx.fillRect(0, 0, W, totalH);

    var y = 0;
    for (var j = 0; j < rows.length; j++) {
      var row = rows[j];
      var lay = layout[j];

      ctx.fillStyle = (j % 2 === 0) ? '#f5f5f6' : '#eeeef0';
      ctx.fillRect(rowX, y, rowW, lay.h);
      ctx.fillStyle = 'rgba(20,24,31,.08)';
      ctx.fillRect(rowX, y + lay.h - 1, rowW, 1);

      /* 算式（可多行） */
      ctx.font = exprFont;
      ctx.fillStyle = '#3a3d42';
      ctx.textAlign = 'left';
      for (var k = 0; k < lay.lines.length; k++) {
        ctx.fillText(lay.lines[k], rowX + padX, y + 10 + 22 + k * 29);
      }

      var baseY = y + 10 + lay.lines.length * 29 + 4 + 27;
      var rightEdge = rowX + rowW - padX;

      /* 结果："= 1,234" 右对齐 */
      var valText = row.text || '';
      ctx.font = resFont;
      var valW = valText ? ctx.measureText(valText).width : 0;
      if (valText) {
        ctx.fillStyle = '#1f2227';
        ctx.textAlign = 'left';
        ctx.fillText(valText, rightEdge - valW, baseY);
      }

      var eqW = 0;
      if (valText) {
        ctx.fillStyle = '#9aa0a8';
        ctx.font = '20px ' + DIGIT_FONT;
        eqW = ctx.measureText('=').width;
        ctx.fillText('=', rightEdge - valW - 8 - eqW, baseY);
      }

      /* 备注胶囊：与结果同一行（在 "=" 左侧） */
      if (row.note) {
        ctx.font = noteFont;
        var maxNoteW = Math.max(40, textW - valW - eqW - 40);
        var noteText = String(row.note);
        var nw = ctx.measureText(noteText).width;
        if (nw > maxNoteW) {
          while (noteText.length > 1 && ctx.measureText(noteText + '…').width > maxNoteW) {
            noteText = noteText.substring(0, noteText.length - 1);
          }
          noteText += '…';
          nw = ctx.measureText(noteText).width;
        }

        var pillH = 22;
        var pillX = rightEdge - valW - 8 - eqW - 14 - nw - 16;
        var pillY = baseY - 17;
        ctx.fillStyle = '#8b9096';
        roundRect(ctx, pillX, pillY, nw + 16, pillH, 5);
        ctx.fill();
        ctx.fillStyle = '#ffffff';
        ctx.textAlign = 'left';
        ctx.fillText(noteText, pillX + 8, pillY + 15);
      }

      y += lay.h;
    }

    /* 底部标题：稿纸名称（未命名时为默认时间名称），居中、浅灰小字；过长时截断 */
    ctx.font = footerFont;
    ctx.fillStyle = '#9aa0a8';
    ctx.textAlign = 'center';
    var title = String(footerText || FOOTER_TEXT);
    var maxTitleW = W - 48;
    if (ctx.measureText(title).width > maxTitleW) {
      while (title.length > 1 && ctx.measureText(title + '…').width > maxTitleW) {
        title = title.substring(0, title.length - 1);
      }
      title += '…';
    }
    ctx.fillText(title, W / 2, contentH + 24);

    return canvas;
  }

  function copyImage() {
    if (!App || !App.getRenderModel) return;

    var rows = App.getRenderModel();
    if (!rows.length) {
      if (root.Persist && root.Persist.flash) root.Persist.flash(t('hist.empty', '暂无稿纸'));
      return;
    }

    var footerText = '';
    if (root.HistoryPanel && root.HistoryPanel.getDisplayName) {
      footerText = root.HistoryPanel.getDisplayName();
    }

    var canvas;
    try {
      canvas = drawPaperToCanvas(rows, footerText);
    } catch (e) {
      return;
    }

    var dataUrl = canvas.toDataURL('image/png');

    if (hostReady && Host && Host.post) {
      Host.post('copyImage', { dataUrl: dataUrl });
      return;
    }

    /* 浏览器预览兜底：直接下载 PNG */
    try {
      var a = doc.createElement('a');
      a.href = dataUrl;
      a.download = 'paper.png';
      a.click();
    } catch (e) { /* 忽略 */ }
  }

  /* ── 记事本导出 ─────────────────────────────────────────────────────── */

  function openExport() {
    if (!exportCard) return;
    exportCard.hidden = false;
  }

  function closeExport() {
    if (!exportCard) return;
    exportCard.hidden = true;
  }

  function wireExport() {
    exportBtn = doc.getElementById('note-export');
    exportCard = doc.getElementById('export-card');
    if (!exportBtn || !exportCard) return;

    exportBtn.addEventListener('click', openExport);
    var closeBtn = doc.getElementById('export-close');
    if (closeBtn) closeBtn.addEventListener('click', closeExport);

    exportOptions = [];
    var options = exportCard.querySelectorAll ? exportCard.querySelectorAll('.export-option') : [];
    for (var i = 0; i < options.length; i++) {
      exportOptions.push(options[i]);
      (function (btn) {
        btn.addEventListener('click', function () {
          closeExport();
          if (root.Notepad && root.Notepad.exportNote) {
            root.Notepad.exportNote(btn.getAttribute('data-format'));
          }
        });
      })(options[i]);
    }

    if (doc.addEventListener) {
      doc.addEventListener('mousedown', function (event) {
        if (!exportCard.hidden && event && event.target && !exportCard.contains(event.target)) {
          closeExport();
        }
      });
      doc.addEventListener('keydown', function (event) {
        if (!exportCard.hidden && event && event.key === 'Escape') closeExport();
      });
    }
  }

  /* ── 启动 ───────────────────────────────────────────────────────────── */

  function boot() {
    lockBtn = doc.getElementById('paper-lock');
    renameBtn = doc.getElementById('paper-rename');
    copyBtn = doc.getElementById('paper-copy-image');
    renameCard = doc.getElementById('rename-card');
    renameOverlay = doc.getElementById('rename-overlay');
    renameInput = doc.getElementById('rename-input');
    renameOk = doc.getElementById('rename-ok');
    renameCancel = doc.getElementById('rename-cancel');

    if (lockBtn) lockBtn.addEventListener('click', onLockClick);
    if (renameBtn) renameBtn.addEventListener('click', openRename);
    if (copyBtn) copyBtn.addEventListener('click', copyImage);
    if (renameOk) renameOk.addEventListener('click', commitRename);
    if (renameCancel) renameCancel.addEventListener('click', closeRename);

    if (renameInput) {
      renameInput.addEventListener('keydown', function (event) {
        if (event.key === 'Enter') { event.preventDefault(); commitRename(); }
        else if (event.key === 'Escape') { event.preventDefault(); closeRename(); }
      });
    }

    if (doc && doc.addEventListener) {
      doc.addEventListener('keydown', function (event) {
        if (!renameOpen) return;
        if (event.key === 'Escape') {
          closeRename();
          if (event.preventDefault) event.preventDefault();
        }
      });

      doc.addEventListener('mousedown', function (event) {
        if (!renameOpen) return;
        var target = event ? event.target : null;
        if (renameCard && renameCard.contains && renameCard.contains(target)) return;
        closeRename();
      });
    }

    if (Host && Host.on) {
      Host.on('copied', function (msg) {
        if (msg && msg.ok && msg.image && root.Persist && root.Persist.flash) {
          root.Persist.flash(t('hist.copyImageOk', '已复制为图片'));
        }
      });
    }

    wireExport();
    refreshAll();

    if (root.I18n && root.I18n.onChange) root.I18n.onChange(refreshAll);
  }

  root.Papers = {
    refreshAll: refreshAll,
    refreshName: refreshName,
    refreshLock: refreshLock
  };

  if (!doc) return;
  if (doc.readyState === 'loading') {
    doc.addEventListener('DOMContentLoaded', boot);
  } else {
    boot();
  }
})(typeof window !== 'undefined' ? window : this);
