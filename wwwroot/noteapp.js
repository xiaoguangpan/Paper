/* ==========================================================================
   计算稿纸 · 富文本记事本（noteapp.js）
   - Quill 2.0 所见即所得；正文 HTML（含图片 base64）存入 SQLite notes 表
   - 与稿纸互斥显示；右侧列表点击条目时切换视图
   - 粘贴/选择图片先压缩再嵌入；支持导出 MD / HTML / PNG / TXT
   ========================================================================== */

(function (root) {
  'use strict';

  var doc = root.document || null;
  var Host = root.Host || null;
  var hostReady = !!(Host && Host.isAvailable && Host.isAvailable());

  var quill = null;
  var workspaceEl = null;
  var viewEl = null;
  var imageInput = null;

  var activeId = '';
  var activeName = '';
  var activeTime = '';
  var locked = false;
  var dirty = false;
  var suppress = false;
  var timer = null;
  var pendingMatch = '';

  function t(key, fallback) {
    return (root.I18n && root.I18n.t) ? root.I18n.t(key, fallback) : (fallback || key);
  }

  function pad2(n) { return (n < 10 ? '0' : '') + n; }

  function nowText() {
    var d = new Date();
    return d.getFullYear() + '/' + pad2(d.getMonth() + 1) + '/' + pad2(d.getDate()) +
      ' ' + pad2(d.getHours()) + ':' + pad2(d.getMinutes());
  }

  function isOpen() {
    return !!(viewEl && !viewEl.hidden && workspaceEl && workspaceEl.classList.contains('note-mode'));
  }

  function flash(text, error) {
    if (root.Persist) {
      if (!error && root.Persist.flash) root.Persist.flash(text);
      else if (root.Persist.refreshStatus) root.Persist.refreshStatus(text, !!error);
    }
  }

  function html() {
    return quill ? quill.root.innerHTML : '';
  }

  function getDisplayName() {
    return activeName || activeTime || nowText();
  }

  function showView() {
    if (!viewEl || !workspaceEl) return;
    viewEl.hidden = false;
    workspaceEl.classList.add('note-mode');
    if (doc.activeElement && doc.activeElement.blur) doc.activeElement.blur();
    /* 记事本页面不需要运算符号侧栏：收起并隐藏入口（列表保持显示） */
    if (root.OperationMenu && root.OperationMenu.close) root.OperationMenu.close();
    syncToolbar();
    if (quill) setTimeout(function () { quill.focus(); syncBlankClass(); }, 60);
  }

  function hideView() {
    if (!viewEl || !workspaceEl) return;
    viewEl.hidden = true;
    workspaceEl.classList.remove('note-mode');
    syncToolbar();
  }

  function syncToolbar() {
    var exportBtn = doc.getElementById('note-export');
    var copyBtn = doc.getElementById('paper-copy-image');
    var lockBtn = doc.getElementById('paper-lock');
    var renameBtn = doc.getElementById('paper-rename');
    var deleteBtn = doc.querySelector('[data-action="deletePaper"]');
    var menuToggle = doc.getElementById('menu-toggle');

    if (exportBtn) exportBtn.hidden = !isOpen();
    if (copyBtn) copyBtn.hidden = isOpen();
    if (menuToggle) menuToggle.hidden = isOpen();
    if (lockBtn) {
      lockBtn.classList.toggle('is-locked', locked);
      lockBtn.setAttribute('aria-pressed', locked ? 'true' : 'false');
      lockBtn.setAttribute('data-tip', locked ? t('tool.unlock', '解锁') : t('tool.lock', '锁定'));
    }
    if (renameBtn) renameBtn.setAttribute('data-tip', t('tool.rename', '修改名称'));
    if (deleteBtn) {
      deleteBtn.setAttribute('data-tip', isOpen() ? t('notepad.title', '记事本') : t('tool.delete', '清空稿纸'));
    }
  }

  function isEditorBlank() {
    if (!quill) return true;
    if (quill.getLength() > 1) return false;
    return !quill.root.querySelector('img,video,iframe');
  }

  function syncBlankClass() {
    if (!quill || !quill.root) return;
    quill.root.classList.toggle('ql-blank', isEditorBlank());
  }

  function setEditorHtml(value) {
    if (!quill) return;
    suppress = true;
    try {
      quill.clipboard.dangerouslyPasteHTML(value || '', 'api');
    } catch (e) {
      quill.setText('');
    }
    quill.enable(!locked);
    suppress = false;
    dirty = false;
    syncBlankClass();
  }

  function flush() {
    if (!hostReady || !Host || !Host.post || !quill) return;
    if (timer) { clearTimeout(timer); timer = null; }
    if (!dirty && activeId) return;
    var body = html();
    if (!body || body === '<p><br></p>') {
      if (!activeId) return;
    }
    dirty = false;
    Host.post('noteSave', {
      id: activeId || null,
      name: activeName,
      html: body,
      locked: locked
    });
  }

  function schedule() {
    if (!hostReady || suppress || !quill) return;
    dirty = true;
    if (timer) clearTimeout(timer);
    timer = setTimeout(flush, 1500);
  }

  function newNote() {
    if (!quill) return;
    /* 从计算稿纸页切过来时，先把当前稿纸存入列表 */
    if (!isOpen() && root.HistoryPanel && root.HistoryPanel.flushNow) root.HistoryPanel.flushNow();
    flush();
    activeId = '';
    activeName = '';
    activeTime = nowText();
    locked = false;
    dirty = false;
    pendingMatch = '';
    setEditorHtml('');
    showView();
    if (root.HistoryPanel && root.HistoryPanel.setActive) root.HistoryPanel.setActive('note', null);
    if (hostReady && Host && Host.post) Host.post('noteList');
  }

  function openNote(id, matchText) {
    if (!id || !hostReady || !Host || !Host.post) return;
    if (!isOpen() && root.HistoryPanel && root.HistoryPanel.flushNow) root.HistoryPanel.flushNow();
    flush();
    pendingMatch = matchText || '';
    Host.post('noteOpen', { id: id });
  }

  function clearNote() {
    if (!isOpen()) return;
    var box = root.ConfirmBox;
    var doClear = function () {
      setEditorHtml('');
      activeId = '';
      activeName = '';
      activeTime = nowText();
      locked = false;
      dirty = true;
      flush();
    };
    if (box && box.open) {
      box.open({
        title: t('notepad.title', '记事本'),
        message: '确定清空当前记事本内容吗？',
        cancelText: t('rename.cancel', '取消'),
        confirmText: t('cf.delete', '确认清空'),
        onConfirm: doClear
      });
    } else doClear();
  }

  function setName(name) {
    activeName = (name || '').trim();
    dirty = true;
    flush();
  }

  function setLocked(value) {
    locked = !!value;
    if (quill) quill.enable(!locked);
    dirty = true;
    flush();
    syncToolbar();
  }

  // -------- 图片粘贴 / 插入 --------
  function compressImageFile(file, callback) {
    var reader = new FileReader();
    reader.onload = function () {
      var img = new Image();
      img.onload = function () {
        var maxSide = 1600;
        var scale = Math.min(1, maxSide / Math.max(img.width, img.height));
        var canvas = doc.createElement('canvas');
        canvas.width = Math.max(1, Math.round(img.width * scale));
        canvas.height = Math.max(1, Math.round(img.height * scale));
        var ctx = canvas.getContext('2d');
        ctx.fillStyle = '#ffffff';
        ctx.fillRect(0, 0, canvas.width, canvas.height);
        ctx.drawImage(img, 0, 0, canvas.width, canvas.height);
        callback(canvas.toDataURL('image/jpeg', 0.85));
      };
      img.onerror = function () { callback(reader.result); };
      img.src = reader.result;
    };
    reader.onerror = function () { callback(''); };
    reader.readAsDataURL(file);
  }

  function insertImage(dataUrl) {
    if (!quill || !dataUrl) return;
    var range = quill.getSelection(true);
    quill.insertEmbed(range.index, 'image', dataUrl, 'user');
    quill.setSelection(range.index + 1, 0, 'api');
    schedule();
  }

  function wireImage() {
    if (!quill || !imageInput) return;
    var toolbar = quill.getModule('toolbar');
    if (toolbar && toolbar.addHandler) {
      toolbar.addHandler('image', function () { imageInput.click(); });
    }

    imageInput.addEventListener('change', function () {
      var file = imageInput.files && imageInput.files[0];
      if (!file) return;
      compressImageFile(file, insertImage);
      imageInput.value = '';
    });

    /* 捕获阶段拦截图片粘贴：Quill 自身的 paste 监听会把剪贴板里的图片也插入一次，
       若只在冒泡阶段 preventDefault，仍会出现两张图。这里在捕获阶段直接截断事件。 */
    quill.root.addEventListener('paste', function (event) {
      var items = event.clipboardData && event.clipboardData.items;
      if (!items) return;
      for (var i = 0; i < items.length; i++) {
        if (items[i].type && items[i].type.indexOf('image/') === 0) {
          var file = items[i].getAsFile();
          if (file) {
            if (event.preventDefault) event.preventDefault();
            if (event.stopImmediatePropagation) event.stopImmediatePropagation();
            else if (event.stopPropagation) event.stopPropagation();
            compressImageFile(file, insertImage);
          }
          return;
        }
      }
    }, true);
  }

  // -------- 导出 --------
  /* 导出用第三方库按需加载：Turndown / html2canvas 只在导出 md / png 时下载，
     启动时不再解析这两份脚本，缩短首屏就绪时间。 */
  function ensureVendor(globalName, src) {
    if (root[globalName]) return Promise.resolve();
    if (!doc || !doc.createElement) return Promise.reject(new Error('vendor unavailable'));
    return new Promise(function (resolve, reject) {
      var script = doc.createElement('script');
      script.src = src;
      script.onload = function () { resolve(); };
      script.onerror = function () { reject(new Error('load ' + globalName + ' failed')); };
      (doc.head || doc.body).appendChild(script);
    });
  }

  function exportNote(format) {
    if (!quill) return Promise.reject(new Error('not ready'));
    var title = getDisplayName();

    if (format === 'txt') {
      return Promise.resolve({ format: 'txt', suggestedName: title, content: quill.getText() });
    }

    if (format === 'md') {
      return ensureVendor('TurndownService', 'vendor/turndown.min.js?v=20261218g').then(function () {
        var htmlValue = html();
        var markdown = title + '\n\n' + quill.getText();
        if (root.TurndownService) {
          var td = new root.TurndownService({ headingStyle: 'atx', bulletListMarker: '-', codeBlockStyle: 'fenced' });
          markdown = '# ' + title + '\n\n' + td.turndown(htmlValue);
        }
        return { format: 'md', suggestedName: title, content: markdown };
      });
    }

    if (format === 'html') {
      var standalone = '<!DOCTYPE html><html><head><meta charset="utf-8"><title>' +
        title + '</title><style>body{font:14px/1.7 "Segoe UI","Microsoft YaHei UI",sans-serif;' +
        'max-width:760px;margin:32px auto;padding:0 20px;color:#2f3237}img{max-width:100%}' +
        'h1,h2,h3{color:#23262b}blockquote{border-left:3px solid #f7902e;margin-left:0;padding-left:12px;color:#6b7078}' +
        '</style></head><body><h1>' + title + '</h1>' + html() + '</body></html>';
      return Promise.resolve({ format: 'html', suggestedName: title, content: standalone });
    }

    if (format === 'png') {
      return ensureVendor('html2canvas', 'vendor/html2canvas.min.js?v=20261218g').then(function () {
      return new Promise(function (resolve, reject) {
        var page = doc.createElement('div');
        page.className = 'note-export-page';
        page.style.cssText = 'position:fixed;left:-10000px;top:0;width:760px;background:#fff;padding:24px 28px;' +
          'font:14px/1.7 "Segoe UI","Microsoft YaHei UI",sans-serif;color:#2f3237;box-sizing:border-box';
        var body = doc.createElement('div');
        body.innerHTML = html();
        var foot = doc.createElement('div');
        foot.style.cssText = 'margin-top:28px;padding-top:12px;border-top:1px solid #eee;text-align:center;' +
          'font-size:13px;color:#9aa0a8';
        foot.textContent = title;
        page.appendChild(body);
        page.appendChild(foot);
        doc.body.appendChild(page);

        var done = function (url) {
          if (page.parentNode) page.parentNode.removeChild(page);
          resolve({ format: 'png', suggestedName: title, content: url });
        };

        if (!root.html2canvas) { done(''); return; }
        root.html2canvas(page, { backgroundColor: '#ffffff', scale: 2, useCORS: true })
          .then(function (canvas) { done(canvas.toDataURL('image/png')); })
          .catch(function (e) {
            if (page.parentNode) page.parentNode.removeChild(page);
            reject(e);
          });
      });
      });
    }

    return Promise.reject(new Error('unknown format'));
  }

  function doExport(format) {
    exportNote(format).then(function (payload) {
      if (!payload || !payload.content || (format === 'png' && !payload.content.startsWith('data:image/png;base64,'))) {
        flash(t('export.title', '导出记事本') + ' 失败', true);
        return;
      }
      if (hostReady && Host && Host.post) {
        Host.post('exportFile', {
          format: payload.format,
          suggestedName: payload.suggestedName,
          content: payload.content
        });
      }
    }).catch(function () {
      flash(t('export.title', '导出记事本') + ' 失败', true);
    });
  }

  // -------- 命中定位 --------
  function highlight(text) {
    if (!quill || !text) return;
    var walker = doc.createTreeWalker(quill.root, NodeFilter.SHOW_TEXT, null, false);
    var node = null;
    while ((node = walker.nextNode())) {
      var index = node.nodeValue.toLowerCase().indexOf(String(text).toLowerCase());
      if (index < 0) continue;
      var range = doc.createRange();
      range.setStart(node, index);
      range.setEnd(node, index + String(text).length);
      var mark = doc.createElement('mark');
      mark.className = 'hit-highlight';
      try {
        range.surroundContents(mark);
        mark.scrollIntoView({ block: 'center' });
        setTimeout(function () {
          if (mark.parentNode) {
            var parent = mark.parentNode;
            parent.replaceChild(doc.createTextNode(mark.textContent), mark);
            parent.normalize();
          }
        }, 4000);
      } catch (e) { /* 跨节点命中忽略 */ }
      return;
    }
  }

  // -------- 宿主消息 --------
  function onSaved(msg) {
    if (!msg || !msg.ok) return;
    if (!activeId && msg.id) activeId = msg.id;
    activeName = msg.name || '';
    activeTime = (msg.date ? String(msg.date).replace(/-/g, '/') + ' ' + (msg.time || '') : nowText());
    dirty = false;
    if (root.HistoryPanel && root.HistoryPanel.onNoteSaved) root.HistoryPanel.onNoteSaved(msg);
  }

  function onOpened(msg) {
    if (!msg || !msg.ok) {
      flash(msg && msg.error ? msg.error : t('err.historyNotFound', '记事本不存在'), true);
      return;
    }
    activeId = msg.id;
    activeName = msg.name || '';
    activeTime = nowText();
    locked = !!msg.locked;
    setEditorHtml(msg.html || '');
    showView();
    if (root.HistoryPanel && root.HistoryPanel.setActive) root.HistoryPanel.setActive('note', msg.id);
    if (pendingMatch) {
      var matchText = pendingMatch;
      pendingMatch = '';
      setTimeout(function () {
        if (matchText) highlight(matchText);
      }, 150);
    }
  }

  function onExported(msg) {
    if (!msg) return;
    flash(msg.ok ? t('exported', '已导出文件') : (msg.error || '导出失败'), !msg.ok);
  }

  function onHistoryOpened(msg) {
    if (!msg || !msg.ok || !isOpen()) return;
    flush();
    hideView();
  }

  function boot() {
    workspaceEl = doc.getElementById('workspace');
    viewEl = doc.getElementById('note-view');
    imageInput = doc.getElementById('note-image-input');
    if (!root.Quill || !doc.getElementById('note-editor')) return;

    quill = new root.Quill('#note-editor', {
      theme: 'snow',
      modules: { toolbar: '#note-toolbar' },
      placeholder: t('note.placeholder', '在这里记录文字，可粘贴图片…')
    });

    quill.on('text-change', function (delta, oldDelta, source) {
      syncBlankClass();
      if (suppress || source === 'api') return;
      schedule();
    });

    wireImage();

    /* 底栏「新建记事本」按钮 */
    var newNoteToolbarBtn = doc.querySelector('.toolbar [data-action="newNote"]');
    if (newNoteToolbarBtn) {
      newNoteToolbarBtn.addEventListener('click', function () { newNote(); });
    }

    var undoBtn = doc.querySelector('.note-undo');
    var redoBtn = doc.querySelector('.note-redo');
    if (undoBtn) undoBtn.addEventListener('click', function () { if (quill.history) quill.history.undo(); });
    if (redoBtn) redoBtn.addEventListener('click', function () { if (quill.history) quill.history.redo(); });

    if (Host && Host.on) {
      Host.on('noteSaved', onSaved);
      Host.on('noteOpened', onOpened);
      Host.on('exported', onExported);
      Host.on('historyOpened', onHistoryOpened);
    }

    if (root.I18n && root.I18n.onChange) {
      root.I18n.onChange(function () {
        if (quill && quill.root) {
          quill.root.setAttribute('data-placeholder', t('note.placeholder', '在这里记录文字，可粘贴图片…'));
        }
      });
    }

    syncToolbar();
    if (hostReady && Host && Host.post) Host.post('noteList');
  }

  root.Notepad = {
    isOpen: isOpen,
    show: showView,
    hide: hideView,
    newNote: newNote,
    openNote: openNote,
    clearNote: clearNote,
    flush: flush,
    getName: function () { return activeName; },
    getDisplayName: getDisplayName,
    setName: setName,
    isLocked: function () { return locked; },
    setLocked: setLocked,
    exportNote: doExport,
    buildExport: exportNote,
    highlight: function (text) { pendingMatch = text || ''; highlight(pendingMatch); },
    onList: function () { if (hostReady && Host && Host.post) Host.post('noteList'); }
  };
  if (doc.readyState === 'loading') doc.addEventListener('DOMContentLoaded', boot);
  else boot();
})(typeof window !== 'undefined' ? window : this);
