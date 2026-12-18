/* ==========================================================================
   计算稿纸 · 稿纸列表（history.js）
   --------------------------------------------------------------------------
   · 纯 JavaScript（ES5 风格：只用 var 与 function），零依赖，不使用 ES Module
   · 加载顺序：倒数第二（... → menu.js → history.js → papertools.js）
   · 职责：
       1) 右侧稿纸列表 —— 点击恢复、单条删除、按类型筛选；默认展开
          计算稿纸与记事本共用列表，右下角按钮可收起/展开
       2) 稿纸快照 —— 内容停止变化 QUIET_DELAY 后写入一次；同一「编辑会话」
          内反复修改只更新时间；空白稿纸不入列表
       3) 当前稿纸的元信息（名称 / 锁定）并随快照一起持久化
   · 数据落点：宿主侧 SQLite（%LOCALAPPDATA%\CalcPaper\CalcPaper.db 的 history 表）
   ========================================================================== */

(function (root) {
  'use strict';

  var doc = root.document || null;
  var Host = root.Host || null;
  var App = root.App || null;

  /* 只有真正运行在 WebView2 宿主里才做读写 */
  var hostReady = !!(Host && Host.isAvailable && Host.isAvailable());

  /* 内容静止多久后落一条记录（毫秒） */
  var QUIET_DELAY = 5000;

  /* 一次最多渲染多少条 */
  var MAX_RENDER = 300;

  var LOCK_SVG =
    '<svg viewBox="0 0 24 24" width="10" height="10" fill="none" stroke="currentColor" ' +
    'stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">' +
    '<rect x="5" y="10.5" width="14" height="9" rx="2"/><path d="M8.5 10.5V8a3.5 3.5 0 0 1 7 0v2.5"/></svg>';

  var PAPER_ICON =
    '<svg viewBox="0 0 24 24" width="12" height="12" fill="none" stroke="currentColor" ' +
    'stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">' +
    '<rect x="4" y="4" width="16" height="16" rx="3"/><path d="M8 9h8M8 13h8M8 17h5"/></svg>';

  var NOTE_ICON =
    '<svg viewBox="0 0 24 24" width="12" height="12" fill="none" stroke="currentColor" ' +
    'stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">' +
    '<path d="M6 3.5h8l4 4V20a1 1 0 0 1-1 1H6a1 1 0 0 1-1-1V4.5a1 1 0 0 1 1-1z"/>' +
    '<path d="M14 3.5V8h4M8.5 12h7M8.5 16h5"/></svg>';

  /* ── DOM ───────────────────────────────────────────────────────────── */
  var panelEl = null;
  var listEl = null;
  var filterBtns = [];
  var toggleBtn = null;
  var collapseBtn = null;
  var paperEl = null;
  var workspaceEl = null;

  /* ── 状态 ───────────────────────────────────────────────────────────── */
  var items = [];              /* 稿纸摘要列表（宿主排序：at 倒序） */
  var noteItems = [];          /* 记事本摘要列表 */
  var activeId = null;         /* 当前打开/编辑对应的稿纸 id；null 表示新稿纸 */
  var activeNoteId = null;     /* 当前打开的记事本 id */
  var filterMode = 'all';      /* all / paper / note */
  var armed = false;           /* 是否已真正输入过（跳过启动瞬间） */
  var suppress = false;        /* 程序化载入期间抑制快照 */
  var dirty = false;           /* 是否有未落库的改动（避免点击列表时白刷时间） */
  var timer = null;
  var pendingPaperMatch = '';  /* 打开稿纸后待定位高亮的检索命中文本 */

  var paperName = '';          /* 当前稿纸名称（空串表示未命名，默认用时间作名称） */
  var paperLocked = false;     /* 当前稿纸是否锁定 */
  var currentTimeText = '';    /* 当前稿纸的默认名称：时间文本（yyyy/MM/dd HH:mm） */

  /* ── 小工具 ─────────────────────────────────────────────────────────── */

  function t(key, fallback) {
    return (root.I18n && root.I18n.t)
      ? root.I18n.t(key, fallback)
      : ((fallback === undefined) ? key : fallback);
  }

  function pad2(n) {
    return (n < 10 ? '0' : '') + n;
  }

  function localDateKey(date) {
    var d = date || new Date();
    return d.getFullYear() + '-' + pad2(d.getMonth() + 1) + '-' + pad2(d.getDate());
  }

  function trimText(s) {
    var str = (s === null || s === undefined) ? '' : String(s);
    return str.replace(/^[\s\u3000]+|[\s\u3000]+$/g, '');
  }

  function isBlankPaper(paper) {
    var rows = (paper && paper.rows) ? paper.rows : [];
    for (var i = 0; i < rows.length; i++) {
      var row = rows[i] || {};
      if (trimText(row.expr) !== '' || trimText(row.note) !== '') {
        return false;
      }
    }
    return true;
  }

  function indexOfId(id) {
    for (var i = 0; i < items.length; i++) {
      if (items[i] && items[i].id === id) return i;
    }
    return -1;
  }

  /* 分组标题：今天 / 昨天 / 「12月10日」（跨年带年份） */
  function dayLabel(dateKey) {
    if (!dateKey) return '';

    if (dateKey === localDateKey(new Date())) {
      return t('hist.today', '今天');
    }

    var yesterday = new Date();
    yesterday.setDate(yesterday.getDate() - 1);
    if (dateKey === localDateKey(yesterday)) {
      return t('hist.yesterday', '昨天');
    }

    var parts = String(dateKey).split('-');
    if (parts.length === 3) {
      var month = parseInt(parts[1], 10);
      var day = parseInt(parts[2], 10);
      var text = t('hist.monthDay', '{0}月{1}日')
        .replace('{0}', String(month))
        .replace('{1}', String(day));

      var thisYear = String(new Date().getFullYear());
      if (parts[0] !== thisYear) {
        return parts[0] + ' ' + text;
      }
      return text;
    }

    return dateKey;
  }

  /* 通知外部（papertools / persist）刷新稿纸名称、锁定按钮状态 */
  function notifyMetaChanged() {
    if (root.Papers && root.Papers.refreshAll) root.Papers.refreshAll();
  }

  /* ── 渲染 ───────────────────────────────────────────────────────────── */

  function buildEmptyState() {
    var box = doc.createElement('div');
    box.className = 'history-empty';

    var title = doc.createElement('div');
    title.className = 'history-empty__title';
    title.textContent = t('hist.empty', '暂无稿纸');
    box.appendChild(title);

    var hint = doc.createElement('div');
    hint.className = 'history-empty__hint';
    hint.textContent = t('hist.emptyHint', '算式停留片刻后会自动记入这里');
    box.appendChild(hint);

    return box;
  }

  function formatItemTime(item) {
    return formatTimeText(item.date, item.time);
  }

  function formatTimeText(date, time) {
    var dateText = String(date || '').replace(/-/g, '/');
    var t = time || '';
    return (dateText + ' ' + t).replace(/\s+$/, '');
  }

  function nowTimeText() {
    var d = new Date();
    return d.getFullYear() + '/' + pad2(d.getMonth() + 1) + '/' + pad2(d.getDate()) +
      ' ' + pad2(d.getHours()) + ':' + pad2(d.getMinutes());
  }

  /* 当前稿纸的展示名称：有自定义名称用名称，否则默认用时间 */
  function getDisplayName() {
    if (paperName) return paperName;
    return currentTimeText || nowTimeText();
  }

  /* 单行条目：类型图标 + （有名称显示名称，无名称显示时间）+ 可选摘要 */
  function buildItem(item, kind, isHit) {
    var row = doc.createElement('div');
    row.className = 'history-item' +
      ((!isHit && ((kind === 'note' && item.id === activeNoteId) || (kind === 'paper' && item.id === activeId))) ? ' is-active' : '');
    row.setAttribute('role', 'listitem');
    row.setAttribute('data-id', item.id || '');
    row.setAttribute('data-kind', kind || item.kind || 'paper');

    var typeIcon = doc.createElement('span');
    typeIcon.className = 'history-item__kind' + (kind === 'note' || item.kind === 'note' ? ' history-item__kind--note' : '');
    typeIcon.innerHTML = (kind === 'note' || item.kind === 'note') ? NOTE_ICON : PAPER_ICON;
    row.appendChild(typeIcon);

    if (item.locked) {
      var lock = doc.createElement('span');
      lock.className = 'history-item__lock';
      lock.innerHTML = LOCK_SVG;
      row.appendChild(lock);
    }

    var main = doc.createElement('span');
    main.className = 'history-item__main';

    var dateTime = isHit ? (item.at || '') : formatItemTime(item);
    var labelText = item.name || item.title || dateTime;
    main.textContent = labelText;
    row.setAttribute('data-tip', item.name ? (item.name + '\n' + dateTime) : labelText);
    row.appendChild(main);

    if (isHit && item.snippet) {
      var snippet = doc.createElement('span');
      snippet.className = 'history-item__snippet';
      snippet.textContent = item.snippet;
      row.appendChild(snippet);
    }

    if (!isHit) {
      var del = doc.createElement('button');
      del.className = 'history-item__del';
      del.type = 'button';
      del.setAttribute('aria-label', t('hist.delete', '删除'));
      del.setAttribute('data-tip', t('hist.delete', '删除'));
      del.innerHTML =
        '<svg viewBox="0 0 12 12" width="10" height="10" aria-hidden="true">' +
        '<path d="M2.7 2.7l6.6 6.6M9.3 2.7l-6.6 6.6" stroke="currentColor" ' +
        'stroke-width="1.5" stroke-linecap="round"/></svg>';
      row.appendChild(del);
    }

    return row;
  }

  function renderInto(el, list, kind, isHit) {
    if (!el) return;
    while (el.firstChild) el.removeChild(el.firstChild);
    if (!list.length) {
      el.appendChild(buildEmptyState());
      return;
    }

    var limit = Math.min(list.length, MAX_RENDER);
    for (var i = 0; i < limit; i++) {
      var item = list[i];
      if (!item || (!item.id && !isHit)) continue;
      el.appendChild(buildItem(item, kind || item.kind || 'paper', isHit));
    }
  }

  function render() {
    if (!listEl) return;

    var combined = [];
    if (filterMode !== 'note') combined = combined.concat(items);
    if (filterMode !== 'paper') {
      for (var n = 0; n < noteItems.length; n++) {
        combined.push({
          id: noteItems[n].id,
          name: noteItems[n].name,
          date: noteItems[n].date,
          time: noteItems[n].time,
          at: noteItems[n].at,
          locked: noteItems[n].locked,
          kind: 'note'
        });
      }
    }
    combined.sort(function (a, b) {
      var ka = String(a.at || '');
      var kb = String(b.at || '');
      if (ka === kb) return 0;
      return ka < kb ? 1 : -1;
    });

    renderInto(listEl, combined, '', false);
  }

  /* ── 快照 ───────────────────────────────────────────────────────────── */

  function snapshotNow() {
    if (timer) {
      clearTimeout(timer);
      timer = null;
    }
    if (!hostReady || !App || !Host || !Host.post) return;

    var paper = App.getPaper();
    if (isBlankPaper(paper)) return;

    dirty = false;
    Host.post('historySave', {
      id: activeId,
      paper: paper,
      name: paperName,
      locked: paperLocked
    });
  }

  /* 内容变化 → 重置静默计时器；到点后落一次快照 */
  function schedule() {
    if (!hostReady || !armed || suppress) return;

    dirty = true;

    if (timer) {
      clearTimeout(timer);
      timer = null;
    }

    timer = setTimeout(function () {
      timer = null;
      if (suppress || !armed) return;
      snapshotNow();
    }, QUIET_DELAY);
  }

  /* 立即落一次（切换稿纸 / 隐藏 / 退出前调用）；没有改动就不必提交 */
  function flushNow() {
    if (timer) {
      clearTimeout(timer);
      timer = null;
    }
    if (suppress || !armed || !dirty) return;
    snapshotNow();
  }

  /* ── 稿纸名称 / 锁定 ─────────────────────────────────────────────────── */

  function getName() { return paperName; }

  function setName(name) {
    var trimmed = trimText(name);
    /* 输入的就是默认时间名称 → 视为未命名（列表里继续显示时间） */
    var autoName = currentTimeText || nowTimeText();
    if (trimmed && trimmed === autoName) trimmed = '';
    paperName = trimmed;
    notifyMetaChanged();
    snapshotNow();
  }

  function isLocked() { return paperLocked; }

  function setLocked(flag) {
    paperLocked = !!flag;
    if (App && App.setLocked) App.setLocked(paperLocked);
    notifyMetaChanged();
    snapshotNow();
  }

  /* 换一张新纸之前：把当前会话落库，然后清空会话状态与名称/锁定 */
  function beforeNewPaper() {
    flushNow();
    activeId = null;
    paperName = '';
    paperLocked = false;
    currentTimeText = '';
    if (App && App.setLocked) App.setLocked(false);
    notifyMetaChanged();
    render();
  }

  /* ── 打开某张稿纸 ───────────────────────────────────────────────────── */

  function openHit(kind, id, matchText) {
    if (!hostReady || !Host || !Host.post || !id) return;

    if (kind === 'note') {
      if (root.Notepad && root.Notepad.openNote) root.Notepad.openNote(id, matchText || '');
      return;
    }

    /* 先把当前这张纸落进列表，避免刚输入的内容丢失 */
    if (root.Notepad && root.Notepad.isOpen && root.Notepad.isOpen()) root.Notepad.flush();
    flushNow();

    pendingPaperMatch = matchText || '';
    suppress = true;
    Host.post('historyOpen', { id: id });
  }

  function openItem(kind, id) {
    openHit(kind, id, '');
  }

  function deleteItem(kind, id) {
    if (!hostReady || !Host || !Host.post || !id) return;
    Host.post(kind === 'note' ? 'noteDelete' : 'historyDelete', { id: id });
  }

  function setActive(kind, id) {
    if (kind === 'note') activeNoteId = id;
    else activeId = id;
    render();
  }

  function onNoteList(msg) {
    noteItems = (msg && msg.items) ? msg.items : [];
    if (activeNoteId && indexOfNote(activeNoteId) < 0) activeNoteId = null;
    render();
  }

  function indexOfNote(id) {
    for (var i = 0; i < noteItems.length; i++) {
      if (noteItems[i] && noteItems[i].id === id) return i;
    }
    return -1;
  }

  function onNoteSaved(msg) {
    if (!msg || !msg.ok) return;
    var entry = {
      id: msg.id,
      date: msg.date,
      time: msg.time,
      at: msg.at,
      name: msg.name || '',
      locked: !!msg.locked,
      preview: msg.preview || ''
    };
    var index = indexOfNote(entry.id);
    if (index >= 0) noteItems[index] = entry;
    else noteItems.unshift(entry);
    activeNoteId = entry.id;
    noteItems.sort(function (a, b) {
      var ka = String(a.at || '');
      var kb = String(b.at || '');
      if (ka === kb) return 0;
      return ka < kb ? 1 : -1;
    });
    render();
  }

  function onNoteDeleted(msg) {
    if (!msg || !msg.ok) return;
    var index = indexOfNote(msg.id);
    if (index >= 0) noteItems.splice(index, 1);
    if (activeNoteId === msg.id) activeNoteId = null;
    render();
  }

  /* ── 侧栏开合（workspace.history-open） ────────────────────────────── */

  function isOpen() {
    return !!(workspaceEl && workspaceEl.classList.contains('history-open'));
  }

  function openPanel() {
    if (!workspaceEl) return;

    /* 双向互斥：运算符号已展开时，先收起它再展开稿纸列表，
       否则 .workspace.menu-open 会把列表宽度强制归零，看起来像点击无效。 */
    if (root.OperationMenu && root.OperationMenu.isOpen && root.OperationMenu.isOpen()) {
      root.OperationMenu.close();
    }

    workspaceEl.classList.add('history-open');
    if (toggleBtn) toggleBtn.setAttribute('aria-expanded', 'true');
    if (panelEl) panelEl.setAttribute('aria-hidden', 'false');
    if (App && App.reflow) App.reflow();
  }

  function closePanel() {
    if (!workspaceEl) return;

    workspaceEl.classList.remove('history-open');
    if (toggleBtn) toggleBtn.setAttribute('aria-expanded', 'false');
    if (panelEl) panelEl.setAttribute('aria-hidden', 'true');
    if (App && App.reflow) App.reflow();
  }

  function togglePanel() {
    if (isOpen()) closePanel();
    else openPanel();
  }

  /* ── 宿主消息 ───────────────────────────────────────────────────────── */

  function onHistoryList(msg) {
    items = (msg && msg.items) ? msg.items : [];

    if (activeId && indexOfId(activeId) < 0) activeId = null;

    render();
  }

  function onHistorySaved(msg) {
    if (!msg || !msg.ok || msg.skipped) return;

    dirty = false;

    var entry = {
      id: msg.id,
      date: msg.date,
      time: msg.time,
      at: msg.at,
      preview: msg.preview || '',
      name: msg.name || '',
      locked: !!msg.locked,
      rowCount: msg.rowCount || 0
    };

    currentTimeText = formatItemTime(entry);

    var index = indexOfId(entry.id);
    if (index >= 0) items[index] = entry;
    else items.push(entry);

    /* 按时间倒序排列：只有时间真的变化（内容/名称/锁定改动）才会换位，
       点开列表不会引起重新排序 */
    items.sort(function (a, b) {
      var ka = String(a.at || '');
      var kb = String(b.at || '');
      if (ka === kb) return 0;
      return ka < kb ? 1 : -1;
    });

    if (msg.isNew || !activeId) activeId = entry.id;

    render();
  }

  function onHistoryOpened(msg) {
    suppress = false;

    if (!msg || !msg.ok) {
      if (root.Persist && root.Persist.refreshStatus) {
        root.Persist.refreshStatus(
          (msg && msg.error) ? msg.error : t('hist.missing', '这张稿纸不存在'),
          true);
      }
      if (Host && Host.post) Host.post('historyList');
      return;
    }

    suppress = true;
    try {
      if (App && App.setPaper) App.setPaper({ rows: msg.rows });
    } finally {
      suppress = false;
    }

    activeId = msg.id;
    paperName = msg.name || '';
    paperLocked = !!msg.locked;

    var foundIndex = indexOfId(msg.id);
    currentTimeText = (foundIndex >= 0 && items[foundIndex])
      ? formatItemTime(items[foundIndex])
      : nowTimeText();

    if (App && App.setLocked) App.setLocked(paperLocked);
    notifyMetaChanged();
    render();

    if (pendingPaperMatch) {
      var matchText = pendingPaperMatch;
      pendingPaperMatch = '';
      if (App && App.highlightMatch) App.highlightMatch(matchText);
    }

    if (root.Persist) {
      if (root.Persist.flash) root.Persist.flash(t('hist.loaded', '已打开稿纸'));
      else if (root.Persist.refreshStatus) root.Persist.refreshStatus(t('hist.loaded', '已打开稿纸'), false);
    }
  }

  function onHistoryDeleted(msg) {
    if (!msg || !msg.ok) return;

    var index = indexOfId(msg.id);
    if (index >= 0) items.splice(index, 1);
    if (activeId === msg.id) activeId = null;

    render();
  }

  /* 启动新建：重置元信息 */
  function onPaperMessage(msg) {
    if (!msg) return;
    if (msg.isNew) {
      activeId = null;
      paperName = '';
      paperLocked = false;
      currentTimeText = '';
      if (App && App.setLocked) App.setLocked(false);
      notifyMetaChanged();
      render();
    }
  }

  function onFlush() {
    flushNow();
  }

  /* ── 事件接线 ───────────────────────────────────────────────────────── */

  function onListClick(event) {
    var target = event.target;
    if (!target || !target.closest) return;

    var itemEl = target.closest('.history-item');
    if (!itemEl) return;

    var id = itemEl.getAttribute('data-id');
    if (!id) return;
    var kind = itemEl.getAttribute('data-kind') || 'paper';

    if (target.closest('.history-item__del')) {
      deleteItem(kind, id);
      return;
    }

    openItem(kind, id);
  }

  function wireListEvents() {
    if (listEl) listEl.addEventListener('click', onListClick);
  }

  function wireControls() {
    var filter = doc.getElementById('list-filter');
    filterBtns = [];
    if (filter && filter.querySelectorAll) {
      var btns = filter.querySelectorAll('[data-filter]');
      for (var i = 0; i < btns.length; i++) {
        filterBtns.push(btns[i]);
        (function (btn) {
          btn.addEventListener('click', function () {
            filterMode = btn.getAttribute('data-filter') || 'all';
            for (var j = 0; j < filterBtns.length; j++) {
              if (filterBtns[j] === btn) filterBtns[j].classList.add('is-on');
              else filterBtns[j].classList.remove('is-on');
            }
            render();
          });
        })(btns[i]);
      }
    }
  }

  function wireToggleButtons() {
    if (toggleBtn) {
      toggleBtn.addEventListener('click', togglePanel);
    }
    if (collapseBtn) {
      collapseBtn.addEventListener('click', closePanel);
    }
  }

  /* 用户真正在稿纸上输入 → 允许产生快照（跳过启动初始状态） */
  function wireUserInputArming() {
    var arm = function (event) {
      if (!event || !event.target || !paperEl) return;
      if (paperEl.contains(event.target)) armed = true;
    };

    doc.addEventListener('keydown', arm, true);
    doc.addEventListener('input', arm, true);
    doc.addEventListener('paste', arm, true);
  }

  function subscribeHostMessages() {
    if (!Host || !Host.on) return;

    Host.on('historyList', onHistoryList);
    Host.on('historySaved', onHistorySaved);
    Host.on('historyOpened', onHistoryOpened);
    Host.on('historyDeleted', onHistoryDeleted);
    Host.on('noteList', onNoteList);
    Host.on('noteSaved', onNoteSaved);
    Host.on('noteDeleted', onNoteDeleted);
    Host.on('paper', onPaperMessage);
    Host.on('flush', onFlush);
  }

  /* ── 启动 ───────────────────────────────────────────────────────────── */

  function boot() {
    panelEl = doc.getElementById('history-panel');
    listEl = doc.getElementById('history-list');
    toggleBtn = doc.getElementById('history-toggle');
    collapseBtn = doc.getElementById('history-collapse');
    paperEl = doc.getElementById('paper');
    workspaceEl = doc.getElementById('workspace');

    /* 默认展开稿纸列表（计算稿纸 / 记事本页面都显示）；点击右下角按钮可收起/展开 */
    if (workspaceEl) workspaceEl.classList.add('history-open');
    if (panelEl) panelEl.setAttribute('aria-hidden', 'false');
    if (toggleBtn) toggleBtn.setAttribute('aria-expanded', 'true');

    wireListEvents();
    wireControls();
    wireToggleButtons();
    wireUserInputArming();

    if (root.I18n && root.I18n.onChange) {
      root.I18n.onChange(function () {
        if (collapseBtn) collapseBtn.setAttribute('data-tip', t('hist.collapse', '收起列表'));
        if (toggleBtn) toggleBtn.setAttribute('data-tip', t('hist.title', '稿纸列表'));
        render();
      });
    }

    if (!hostReady) {
      render();
      return;
    }

    subscribeHostMessages();
    render();

    if (App && App.onRowsChanged) App.onRowsChanged(schedule);

    if (Host && Host.post) Host.post('historyList');
  }

  /* ── 对外 API（papertools.js / persist.js / menu.js 共用） ───────────── */

  root.HistoryPanel = {
    open: openPanel,
    close: closePanel,
    toggle: togglePanel,
    isOpen: isOpen,
    flushNow: flushNow,
    getName: getName,
    getDisplayName: getDisplayName,
    setName: setName,
    isLocked: isLocked,
    setLocked: setLocked,
    beforeNewPaper: beforeNewPaper,
    closePanel: closePanel,
    setActive: setActive,
    openHit: openHit,
    onNoteSaved: onNoteSaved,
    onNoteList: onNoteList
  };

  if (!doc) return;

  if (doc.readyState === 'loading') {
    doc.addEventListener('DOMContentLoaded', boot);
  } else {
    boot();
  }
})(typeof window !== 'undefined' ? window : this);
