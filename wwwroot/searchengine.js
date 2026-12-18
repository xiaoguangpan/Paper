/* ==========================================================================
   计算稿纸 · 全局查找浮层（searchengine.js）
   - 入口在标题栏「窗口置顶」左侧；点击打开模糊背景 + 独立结果卡片
   - 普通文字：子串；含 *：通配符；/.../ 或正则元字符：正则（由宿主统一识别）
   - 结果按「稿纸 / 记事本」分组列出；点击或回车打开对应条目并高亮命中
   ========================================================================== */

(function (root) {
  'use strict';

  var doc = root.document || null;
  var Host = root.Host || null;
  var hostReady = !!(Host && Host.isAvailable && Host.isAvailable());

  var PAPER_ICON =
    '<svg viewBox="0 0 24 24" width="13" height="13" fill="none" stroke="currentColor" ' +
    'stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">' +
    '<rect x="4" y="4" width="16" height="16" rx="3"/><path d="M8 9h8M8 13h8M8 17h5"/></svg>';

  var NOTE_ICON =
    '<svg viewBox="0 0 24 24" width="13" height="13" fill="none" stroke="currentColor" ' +
    'stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">' +
    '<path d="M6 3.5h8l4 4V20a1 1 0 0 1-1 1H6a1 1 0 0 1-1-1V4.5a1 1 0 0 1 1-1z"/>' +
    '<path d="M14 3.5V8h4M8.5 12h7M8.5 16h5"/></svg>';

  var toggleBtn = null;
  var overlay = null;
  var input = null;
  var closeBtn = null;
  var resultsEl = null;
  var timer = null;
  var opened = false;
  var hits = [];
  var activeIndex = -1;
  var sentQuery = '';
  var query = '';
  var errorText = '';

  function t(key, fallback) {
    return (root.I18n && root.I18n.t) ? root.I18n.t(key, fallback) : (fallback || key);
  }

  function clearNode(el) {
    if (!el) return;
    while (el.firstChild) el.removeChild(el.firstChild);
  }

  function valueOfInput() {
    return input && input.value ? String(input.value).replace(/^\s+|\s+$/g, '') : '';
  }

  function setActive(index) {
    if (!resultsEl) return;
    var nodes = resultsEl.querySelectorAll('.search-hit');
    if (!nodes.length) { activeIndex = -1; return; }
    if (index < 0) index = nodes.length - 1;
    if (index >= nodes.length) index = 0;
    activeIndex = index;
    for (var i = 0; i < nodes.length; i++) {
      if (i === activeIndex) nodes[i].classList.add('is-active');
      else nodes[i].classList.remove('is-active');
    }
    var activeNode = nodes[activeIndex];
    if (activeNode && activeNode.scrollIntoView) {
      try { activeNode.scrollIntoView({ block: 'nearest' }); } catch (e) { /* 忽略 */ }
    }
  }

  function buildEmpty(text) {
    var empty = doc.createElement('div');
    empty.className = 'search-empty';
    empty.textContent = text;
    return empty;
  }

  function buildHit(hit, index) {
    var row = doc.createElement('button');
    row.type = 'button';
    row.className = 'search-hit' + (index === activeIndex ? ' is-active' : '');
    row.setAttribute('data-index', String(index));
    row.setAttribute('data-kind', hit.kind || 'paper');
    row.setAttribute('data-id', hit.id || '');

    var kindEl = doc.createElement('span');
    kindEl.className = 'search-hit__kind' + (hit.kind === 'note' ? ' search-hit__kind--note' : '');
    kindEl.innerHTML = (hit.kind === 'note') ? NOTE_ICON : PAPER_ICON;
    row.appendChild(kindEl);

    var title = doc.createElement('span');
    title.className = 'search-hit__title';
    title.textContent = hit.title || hit.id || '';
    row.appendChild(title);

    var time = doc.createElement('span');
    time.className = 'search-hit__time';
    time.textContent = hit.at || '';
    row.appendChild(time);

    if (hit.snippet) {
      var snippet = doc.createElement('span');
      snippet.className = 'search-hit__snippet';
      snippet.textContent = hit.snippet;
      row.appendChild(snippet);
    }

    return row;
  }

  function renderResults() {
    if (!resultsEl) return;
    clearNode(resultsEl);

    if (!query) {
      resultsEl.hidden = true;
      return;
    }

    resultsEl.hidden = false;

    if (errorText) {
      resultsEl.appendChild(buildEmpty(errorText));
      return;
    }

    if (!hits.length) {
      resultsEl.appendChild(buildEmpty(t('search.noResult', '未找到匹配内容')));
      return;
    }

    var kinds = ['paper', 'note'];
    var flatIndex = 0;
    for (var k = 0; k < kinds.length; k++) {
      var kind = kinds[k];
      var groupHits = [];
      for (var i = 0; i < hits.length; i++) {
        if ((hits[i].kind || 'paper') === kind) groupHits.push(hits[i]);
      }
      if (!groupHits.length) continue;

      var group = doc.createElement('div');
      group.className = 'search-group';
      group.setAttribute('data-kind', kind);

      var head = doc.createElement('div');
      head.className = 'search-group__head';
      var label = doc.createElement('span');
      label.textContent = kind === 'note' ? t('list.note', '记事本') : t('list.paper', '稿纸');
      head.appendChild(label);
      var count = doc.createElement('span');
      count.className = 'search-group__count';
      count.textContent = String(groupHits.length);
      head.appendChild(count);
      group.appendChild(head);

      for (var j = 0; j < groupHits.length; j++) {
        group.appendChild(buildHit(groupHits[j], flatIndex));
        flatIndex++;
      }
      resultsEl.appendChild(group);
    }

    if (activeIndex >= hits.length) activeIndex = hits.length ? 0 : -1;
    if (activeIndex < 0 && hits.length) activeIndex = 0;
    setActive(activeIndex);
  }

  function sendQuery() {
    var q = valueOfInput();
    query = q;
    errorText = '';
    if (!q) {
      hits = [];
      activeIndex = -1;
      sentQuery = '';
      renderResults();
      return;
    }
    if (!hostReady || !Host || !Host.post) {
      hits = [];
      activeIndex = -1;
      renderResults();
      return;
    }
    sentQuery = q;
    Host.post('search', { query: q, limit: 200 });
  }

  function openHitAt(index) {
    if (!hits.length || index < 0 || index >= hits.length) return;
    var hit = hits[index];
    var matchText = hit.match || query;
    closeBox();
    if (root.HistoryPanel && root.HistoryPanel.openHit) {
      root.HistoryPanel.openHit(hit.kind || 'paper', hit.id, matchText);
    }
  }

  function openBox() {
    if (!overlay) return;
    opened = true;
    overlay.hidden = false;
    if (toggleBtn) {
      toggleBtn.setAttribute('aria-expanded', 'true');
      toggleBtn.setAttribute('aria-pressed', 'true');
    }
    try { input.focus(); input.select(); } catch (e) { /* 忽略 */ }
  }

  function closeBox() {
    if (!overlay) return;
    opened = false;
    overlay.hidden = true;
    if (toggleBtn) {
      toggleBtn.setAttribute('aria-expanded', 'false');
      toggleBtn.setAttribute('aria-pressed', 'false');
    }
    if (timer) { clearTimeout(timer); timer = null; }
    if (input) input.value = '';
    query = '';
    sentQuery = '';
    hits = [];
    activeIndex = -1;
    errorText = '';
    if (resultsEl) {
      clearNode(resultsEl);
      resultsEl.hidden = true;
    }
    if (toggleBtn) { try { toggleBtn.focus(); } catch (e) { /* 忽略 */ } }
  }

  function onResult(msg) {
    if (!opened) return;
    var current = valueOfInput();
    if (!current) return;
    if (msg && typeof msg.query === 'string' && msg.query && msg.query !== current) return;

    if (!msg || !msg.ok) {
      hits = [];
      activeIndex = -1;
      errorText = t('search.invalid', '查找表达式无效');
      renderResults();
      return;
    }

    errorText = '';
    hits = msg.hits || [];
    activeIndex = hits.length ? 0 : -1;
    renderResults();
  }

  function onInputKeyDown(event) {
    if (!event) return;
    if (event.key === 'ArrowDown') {
      if (hits.length) { event.preventDefault(); setActive(activeIndex + 1); }
    } else if (event.key === 'ArrowUp') {
      if (hits.length) { event.preventDefault(); setActive(activeIndex - 1); }
    } else if (event.key === 'Enter') {
      event.preventDefault();
      if (timer) { clearTimeout(timer); timer = null; }
      if (valueOfInput() !== sentQuery || !hits.length) sendQuery();
      else openHitAt(activeIndex);
    } else if (event.key === 'Escape') {
      event.preventDefault();
      if (event.stopPropagation) event.stopPropagation();
      closeBox();
    }
  }

  function onResultsClick(event) {
    var target = event ? event.target : null;
    if (!target || !target.closest) return;
    var row = target.closest('.search-hit');
    if (!row) return;
    var idx = parseInt(row.getAttribute('data-index'), 10);
    if (!isNaN(idx)) openHitAt(idx);
  }

  function onResultsOver(event) {
    var target = event ? event.target : null;
    if (!target || !target.closest) return;
    var row = target.closest('.search-hit');
    if (!row) return;
    var idx = parseInt(row.getAttribute('data-index'), 10);
    if (!isNaN(idx) && idx !== activeIndex) setActive(idx);
  }

  function boot() {
    toggleBtn = doc.getElementById('search-toggle');
    overlay = doc.getElementById('search-overlay');
    input = doc.getElementById('search-input');
    closeBtn = doc.getElementById('search-close');
    resultsEl = doc.getElementById('search-results');
    if (!toggleBtn || !overlay || !input || !resultsEl) return;

    if (input.getAttribute('data-i18n-placeholder') === 'search.placeholder') {
      input.setAttribute('placeholder', t('search.placeholder', '查找全部内容（* 通配 / 正则）'));
    }

    toggleBtn.addEventListener('click', function () {
      if (opened) closeBox();
      else openBox();
    });

    if (closeBtn) closeBtn.addEventListener('click', closeBox);

    overlay.addEventListener('mousedown', function (event) {
      if (event && event.target === overlay) closeBox();
    });

    input.addEventListener('input', function () {
      if (timer) clearTimeout(timer);
      timer = setTimeout(function () {
        timer = null;
        sendQuery();
      }, 220);
    });

    input.addEventListener('keydown', onInputKeyDown);
    resultsEl.addEventListener('click', onResultsClick);
    resultsEl.addEventListener('mousemove', onResultsOver);

    if (Host && Host.on) Host.on('searchResult', onResult);

    if (root.I18n && root.I18n.onChange) {
      root.I18n.onChange(function () {
        if (input) input.setAttribute('placeholder', t('search.placeholder', '查找全部内容（* 通配 / 正则）'));
        if (opened && query) renderResults();
      });
    }
  }

  root.SearchUI = { open: openBox, close: closeBox, isOpen: function () { return opened; } };

  if (!doc) return;
  if (doc.readyState === 'loading') doc.addEventListener('DOMContentLoaded', boot);
  else boot();
})(typeof window !== 'undefined' ? window : this);