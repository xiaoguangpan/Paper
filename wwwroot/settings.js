/* ==========================================================================
   计算稿纸 · 设置浮层（settings.js）
   --------------------------------------------------------------------------
   · 纯 JavaScript（ES5 风格：只用 var 与 function），零依赖，不使用 ES Module
   · 加载顺序固定为：bridge.js → calc-engine.js → app.js → tooltip.js → persist.js → settings.js
   · 职责（Task 6）：
       1) 统一接线底部「设置」按钮（persist.js 不再接线该按钮）
       2) 浮层显隐：按钮切换展开/收起、Esc 收起、点击面板外部收起
       3) 设置项回显与交互：
            · 三角函数：角度 / 弧度
            · 结果千分位：开关
            · 开机自启动：开关
            · 全局快捷键：单值录制（点击胶囊→按键→Esc 取消 / Delete 清空）+ 重置
       4) 角度制 / 千分位：本地立即 App.applySettings 并通知宿主持久化；
          开机自启动：只通知宿主，界面状态以宿主回发的真实状态为准（失败会回滚）；
          全局快捷键：本地先回显 + 通知宿主持久化，冲突错误（hotkeyError）以红字提示
       5) 宿主不可用（普通浏览器打开设计稿）：面板仍能打开/查看/切换，也仍可录制
          快捷键，但只作用于本地、不发宿主消息；开机自启动开关呈不可用观感
       6) 「关于」浮层（Task 11）：设置面板底部入口 → 独立「关于」卡片
          （版本号经 getAppInfo 由宿主运行时回包；三行链接经 openExternal 由宿主
          白名单用默认浏览器打开）；Esc / 点击外部 / 关闭按钮收起，与设置面板互斥
   ========================================================================== */

(function (root) {
  'use strict';

  var doc = root.document || null;
  var Host = root.Host || null;
  var App = root.App || null;
  var Persist = root.Persist || null;

  /* 取词（i18n.js 未加载时回退 key 本身，保证本模块可独立加载） */
  function t(key, fallback) {
    return (root.I18n && root.I18n.t) ? root.I18n.t(key, fallback) : ((fallback === undefined) ? key : fallback);
  }

  /* 模板取词（词条里的 %s 替换为参数） */
  function tf(key, a) {
    if (root.I18n && root.I18n.tf) return root.I18n.tf(key, a);
    return t(key);
  }

  /* 面板与各控件（init 时获取） */
  var panel = null;                 /* #settings-card */
  var trigger = null;               /* [data-action="settings"] */
  var closeButton = null;           /* #settings-close */
  var angleOptions = [];            /* [{ el, value }]：角度 / 弧度两个分段 */
  var groupingSwitch = null;        /* #settings-grouping */
  var bootSwitch = null;            /* #settings-boot */
  var hotkeyPill = null;            /* #settings-hotkey-key */
  var hotkeyReset = null;           /* #settings-hotkey-reset */
  var hotkeyErrorEl = null;         /* #settings-hotkey-error */
  var hotkeyHintEl = null;          /* #settings-hotkey-hint */

  /* 「关于」浮层（入口在设置面板底部；显隐由本文件控制） */
  var aboutCard = null;             /* #about-card */
  var aboutEntry = null;            /* #settings-about-entry */
  var aboutClose = null;            /* #about-close */
  var aboutVersionEl = null;        /* #about-version */

  /* 语言下拉（设置面板第一行） */
  var langPill = null;              /* #settings-language */
  var langValueEl = null;           /* #settings-language-value */
  var langMenu = null;              /* #settings-language-menu */
  var langOpened = false;           /* 下拉是否展开 */
  var lastVersion = '';             /* 最近一次回包的版本号（语言切换时重新拼接文案） */

  /* 当前设置快照：打开面板时用于回显，并随宿主回发持续更新 */
  var current = {
    angleMode: 'deg',
    useGrouping: true,
    fontFamily: '',
    fontSize: 'md',
    decimals: -1,
    roundMode: 'round',
    startOnBoot: false,
    globalHotkey: '',
    hotkeyError: ''
  };

  /* 数字字体 / 字号 / 小数位 / 舍入方式控件 */
  var fontSelect = null;
  var decimalsSelect = null;
  var roundSelect = null;
  var fontSizeButtons = [];

  /* 面板是否处于展开状态 */
  var opened = false;

  /* 「关于」浮层是否处于展开状态；版本号是否已向宿主拉取过（每次运行读一次） */
  var aboutOpened = false;
  var aboutInfoRequested = false;

  /* 快捷键录制状态 */
  var recording = false;
  var recordingHandler = null;
  /* 双击识别：上一次按下的键与时间戳 */
  var lastKey = null;
  var lastKeyTime = 0;
  /* 双击键取值前缀（存储值恒为中文规范，与宿主 AppSettings.DoubleKeyPrefix 一致；
     界面显示按当前语言本地化，见 displayHotkey） */
  var DOUBLE_KEY_PREFIX = '双击 ';

  /* 双击判定的时间窗（毫秒） */
  var DOUBLE_TAP_MS = 400;
  /* 录制轻提示的自动消失计时器 */
  var hintTimer = null;

  /* ======================================================================
     一、小工具
     ====================================================================== */

  /* 宿主（WebView2）是否可用 */
  function hostReady() {
    return !!(Host && Host.isAvailable && Host.isAvailable());
  }

  /* target 是否位于 node 之内（不用 Element.contains，兼容性更好） */
  function isInside(node, target) {
    var cur = target;
    while (cur) {
      if (cur === node) return true;
      cur = cur.parentNode || null;
    }
    return false;
  }

  /* 轻量提示：借用底部状态文字（非错误态），不弹任何对话框 */
  function hint(text) {
    if (Persist && Persist.refreshStatus) Persist.refreshStatus(text, false);
  }

  /* 安全地挂点击事件 */
  function onClick(el, handler) {
    if (el && el.addEventListener) el.addEventListener('click', handler);
  }

  /* 开关（.switch）的键盘可达：Enter / 空格 等同点击 */
  function onSwitchKey(toggle) {
    return function (event) {
      var key = event ? event.key : null;
      if (key === 'Enter' || key === ' ' || key === 'Spacebar') {
        if (event.preventDefault) event.preventDefault();
        toggle();
      }
    };
  }

  /* ======================================================================
     二、渲染（把 current 回显到控件）
     ====================================================================== */

  function renderSwitch(el, on) {
    if (!el) return;
    if (on) el.classList.add('is-on');
    else el.classList.remove('is-on');
    el.setAttribute('aria-checked', on ? 'true' : 'false');
  }

  function render() {
    /* 角度 / 弧度高亮 */
    for (var i = 0; i < angleOptions.length; i++) {
      var opt = angleOptions[i];
      if (opt.value === current.angleMode) opt.el.classList.add('is-on');
      else opt.el.classList.remove('is-on');
    }

    /* 千分位开关 */
    renderSwitch(groupingSwitch, current.useGrouping === true);

    /* 数字字体 / 字号 / 小数位数 / 舍入方式 */
    if (fontSelect) fontSelect.value = current.fontFamily || '';
    if (decimalsSelect) decimalsSelect.value = String(typeof current.decimals === 'number' ? current.decimals : -1);
    if (roundSelect) roundSelect.value = current.roundMode || 'round';
    for (var f = 0; f < fontSizeButtons.length; f++) {
      var sizeBtn = fontSizeButtons[f];
      if (sizeBtn.getAttribute('data-size') === current.fontSize) sizeBtn.classList.add('is-on');
      else sizeBtn.classList.remove('is-on');
    }

    /* 开机自启动开关（+ 宿主不可用时的弱化态） */
    renderSwitch(bootSwitch, current.startOnBoot === true);
    if (bootSwitch) {
      if (hostReady()) bootSwitch.classList.remove('is-disabled');
      else bootSwitch.classList.add('is-disabled');
    }

    /* 全局快捷键胶囊（录制中不覆盖其临时文案）；
       空值显示为「未设置」 */
    if (hotkeyPill && !recording) {
      hotkeyPill.textContent = current.globalHotkey ? displayHotkey(current.globalHotkey) : t('set.hotkeyUnset');
    }

    /* 快捷键冲突提示（红字） */
    renderHotkeyError();
  }

  /* 冲突提示：有 hotkeyError 显示红字，否则清除 */
  function renderHotkeyError() {
    if (!hotkeyErrorEl) return;
    var msg = current.hotkeyError ? String(current.hotkeyError) : '';
    if (msg) {
      hotkeyErrorEl.textContent = msg;
      hotkeyErrorEl.hidden = false;
    } else {
      hotkeyErrorEl.textContent = '';
      hotkeyErrorEl.hidden = true;
    }
  }

  /* ======================================================================
     三、展开 / 收起
     ====================================================================== */

  function openPanel() {
    if (!panel) return;
    closeAbout();                     /* 与「关于」浮层互斥：打开设置前先收起关于 */
    opened = true;
    panel.hidden = false;

    /* 先用本地快照回显，再向宿主拉一次最新设置（保证与注册表实际状态一致） */
    render();
    if (Persist && Persist.requestSettings) Persist.requestSettings();
  }

  function closePanel() {
    if (!panel) return;
    if (recording) stopRecording();
    hideRecordHint();
    closeLangMenu();
    opened = false;
    panel.hidden = true;
  }

  function togglePanel() {
    if (opened) closePanel();
    else openPanel();
  }

  /* ======================================================================
     三之二、「关于」浮层（独立卡片；入口在设置面板底部）
     ----------------------------------------------------------------------
     · 打开：收起设置面板 → 显示「关于」卡片 → 首次向宿主拉取版本号
     · 关闭：Esc / 点击卡片外部 / 右上角关闭按钮
     · 三行链接：页面只带稳定枚举 data-target（repo / releases / issues），
       实际打开的地址由宿主白名单决定（src/ShellIntegration.cs）；宿主不可用
       （普通浏览器预览）时仅给轻提示，不打开任何页面
     ====================================================================== */

  function openAbout() {
    if (!aboutCard) return;
    closePanel();                     /* 与设置面板互斥：先收起设置面板 */
    aboutOpened = true;
    aboutCard.hidden = false;

    /* 版本号由宿主运行时读取（读一次即可；未回包时保持「版本 —」） */
    if (!aboutInfoRequested && hostReady() && Host && Host.post) {
      aboutInfoRequested = true;
      Host.post('getAppInfo');
    }

    if (aboutClose && aboutClose.focus) {
      try { aboutClose.focus(); } catch (e) { /* 忽略 */ }
    }
  }

  function closeAbout() {
    if (!aboutCard) return;
    aboutOpened = false;
    aboutCard.hidden = true;
  }

  /* 三行链接：交给宿主用默认浏览器打开（宿主白名单校验） */
  function onAboutLink(target) {
    if (!target) return;
    if (hostReady() && Host && Host.post) {
      Host.post('openExternal', { target: target });
    } else {
      hint(t('about.appOnly'));
    }
  }

  /* 版本号回包（{type:'appInfo', version}）→「版本 v2.0.0」 */
  function onAppInfo(msg) {
    if (!msg) return;
    lastVersion = msg.version ? String(msg.version).replace(/^v/i, '') : '';
    renderVersion();
  }

  /* 版本行文案（语言切换时重新拼接） */
  function renderVersion() {
    if (!aboutVersionEl) return;
    aboutVersionEl.textContent = lastVersion
      ? (t('about.version') + ' v' + lastVersion)
      : (t('about.version') + ' —');
  }

  function onAboutKeyDown(event) {
    if (!aboutOpened) return;
    if (event && event.key === 'Escape') {
      closeAbout();
      if (event.preventDefault) event.preventDefault();
      if (event.stopPropagation) event.stopPropagation();
    }
  }

  function onAboutMouseDown(event) {
    if (!aboutOpened) return;
    var target = event ? event.target : null;
    if (aboutCard && isInside(aboutCard, target)) return;   /* 卡片内部：不关闭 */
    if (trigger && isInside(trigger, target)) return;       /* 设置按钮：交给它自己切换 */
    closeAbout();
  }

  /* ======================================================================
     三之三、语言下拉（设置面板第一行）
     ----------------------------------------------------------------------
     · 选项来自 I18n.LANGUAGES，语言名用各自语言书写（「中文 / English /
       日本語 / 한국어」），不随界面语言变化
     · 选择后：I18n.setLanguage(code) → 立即替换整页静态文案并广播各模块
       重渲染动态文案（行 / 抽屉 / 状态栏 / 文件名行）→ 再发
       setSettings{language} 由宿主持久化，并同步更新窗口标题 / 托盘 / 跳转列表
     · 收起方式：再次点胶囊、点下拉外部、Esc（均**不**关闭设置面板）
     ====================================================================== */

  function langList() {
    return (root.I18n && root.I18n.LANGUAGES) ? root.I18n.LANGUAGES : [{ code: 'zh-CN', name: '中文' }];
  }

  function currentLang() {
    return (root.I18n && root.I18n.getLanguage) ? root.I18n.getLanguage() : 'zh-CN';
  }

  function langName(code) {
    var list = langList();
    for (var i = 0; i < list.length; i++) {
      if (list[i].code === code) return list[i].name;
    }
    return code;
  }

  /* 重建下拉选项并同步胶囊上的当前语言名 */
  function renderLangMenu() {
    if (!langMenu) return;
    while (langMenu.firstChild) langMenu.removeChild(langMenu.firstChild);

    var cur = currentLang();
    var list = langList();
    for (var i = 0; i < list.length; i++) {
      var opt = doc.createElement('button');
      opt.type = 'button';
      opt.className = (list[i].code === cur) ? 'lang-option is-on' : 'lang-option';
      opt.setAttribute('role', 'option');
      opt.setAttribute('data-lang', list[i].code);
      if (list[i].code === cur) opt.setAttribute('aria-selected', 'true');
      opt.textContent = list[i].name;
      langMenu.appendChild(opt);
    }

    if (langValueEl) langValueEl.textContent = langName(cur);
  }

  function openLangMenu() {
    if (!langMenu) return;
    langOpened = true;
    langMenu.hidden = false;
    if (langPill) langPill.setAttribute('aria-expanded', 'true');
    renderLangMenu();
  }

  function closeLangMenu() {
    if (!langMenu) return;
    langOpened = false;
    langMenu.hidden = true;
    if (langPill) langPill.setAttribute('aria-expanded', 'false');
  }

  function toggleLangMenu() {
    if (langOpened) closeLangMenu();
    else openLangMenu();
  }

  /* 选中某语言：立即切换界面文案 → 通知宿主持久化（宿主同步窗口标题/托盘/跳转列表） */
  function chooseLanguage(code) {
    closeLangMenu();
    if (!code) return;
    if (!(root.I18n && root.I18n.setLanguage && root.I18n.isSupported(code))) return;

    root.I18n.setLanguage(code);   /* 内部会 applyDom + 广播 onChange（各模块自渲染） */
    renderLangMenu();
    render();                      /* 快捷键胶囊等按新语言重渲染 */
    renderVersion();

    if (hostReady() && Host && Host.post) {
      Host.post('setSettings', { language: code });
    }
  }

  /* 点下拉外部 / 按 Esc：只收起下拉，不关设置面板 */
  function onLangDocMouseDown(event) {
    if (!langOpened) return;
    var target = event ? event.target : null;
    if (langPill && isInside(langPill, target)) return;    /* 胶囊：交给它自己切换 */
    if (langMenu && isInside(langMenu, target)) return;    /* 选项：交给其点击处理 */
    closeLangMenu();
  }

  function onLangKeyDown(event) {
    if (!langOpened) return;
    if (event && event.key === 'Escape') {
      consume(event);
      closeLangMenu();
    }
  }

  /* 语言切换后的本模块重渲染（其它模块各自注册了自己的 onChange） */
  function onLanguageChanged() {
    renderLangMenu();
    render();
    renderVersion();
  }

  /* ======================================================================
     四、三项设置交互
     ====================================================================== */

  /* 角度制 / 弧度制：本地立即生效 + 通知宿主持久化 */
  function chooseAngle(mode) {
    if (mode !== 'deg' && mode !== 'rad') return;
    current.angleMode = mode;
    if (App && App.applySettings) App.applySettings({ angleMode: mode });
    if (hostReady() && Host.post) Host.post('setSettings', { angleMode: mode });
    render();
  }

  /* 结果千分位：本地立即生效 + 通知宿主持久化 */
  function toggleGrouping() {
    var next = !(current.useGrouping === true);
    current.useGrouping = next;
    if (App && App.applySettings) App.applySettings({ useGrouping: next });
    if (hostReady() && Host.post) Host.post('setSettings', { useGrouping: next });
    render();
  }

  /* 数字字体：本地立即生效 + 通知宿主持久化 */
  function chooseFont(family) {
    current.fontFamily = family || '';
    if (App && App.applySettings) App.applySettings({ fontFamily: current.fontFamily });
    if (hostReady() && Host.post) Host.post('setSettings', { fontFamily: current.fontFamily });
    render();
  }

  /* 字体大小档位：统一作用于算式、结果与稿纸列表 */
  function chooseFontSize(size) {
    if (size !== 'sm' && size !== 'md' && size !== 'lg' && size !== 'xl') return;
    current.fontSize = size;
    if (App && App.applySettings) App.applySettings({ fontSize: size });
    if (hostReady() && Host.post) Host.post('setSettings', { fontSize: size });
    render();
  }

  /* 小数位数：-1 = 不限制；0~6 = 固定位数（配合舍入方式） */
  function chooseDecimals(value) {
    var n = parseInt(value, 10);
    if (isNaN(n) || n < -1 || n > 6) n = -1;
    current.decimals = n;
    if (App && App.applySettings) App.applySettings({ decimals: n, roundMode: current.roundMode });
    if (hostReady() && Host.post) Host.post('setSettings', { decimals: n });
    render();
  }

  /* 舍入方式：四舍五入 / 向上取整 / 向下取整 */
  function chooseRound(mode) {
    if (mode !== 'round' && mode !== 'ceil' && mode !== 'floor') return;
    current.roundMode = mode;
    if (App && App.applySettings) App.applySettings({ roundMode: mode, decimals: current.decimals });
    if (hostReady() && Host.post) Host.post('setSettings', { roundMode: mode });
    render();
  }

  /* 开机自启动：只通知宿主；不在本地先行改状态，等宿主回发实际状态再回显。
     失败时宿主会回发实际状态（回滚）并用 error 提示。 */
  function toggleBoot() {
    if (!hostReady()) {
      hint(t('set.appOnly'));
      return;
    }
    if (Host && Host.post) {
      Host.post('setSettings', { startOnBoot: !(current.startOnBoot === true) });
    }
  }

  /* ======================================================================
     四之二、全局快捷键（单值：组合键 或 双击键）
     ----------------------------------------------------------------------
     · 面板上只有一个可录制的取值胶囊：组合键（如 Alt+C）、双击键（如 双击 Alt），
       或空值时的「未设置」
     · 点击胶囊进入录制态：
         - 修饰键 + 主键 → 组合键串（Ctrl/Alt/Shift/Win 之一 + 主键）
         - 400ms 内连按两次同一「修饰键 / 不参与打字的键（F1–F12、CapsLock、Tab）」
           → 双击键
         - 只按普通字母 / 数字且无修饰键 → 拒绝，保持录制并给 2 秒轻提示
         - Esc 取消（不发消息）；Backspace / Delete 清空（发空值）
     · 完成后通知宿主 setSettings.globalHotkey；宿主回发后以宿主为准
     · 宿主不可用（浏览器预览）：仍可录制与显示，只更新本地、不发宿主消息
     ====================================================================== */

  /* 是否为纯修饰键（按下它本身不足以构成组合键） */
  function isModifierKey(key) {
    return key === 'Control' || key === 'Alt' || key === 'Shift' ||
           key === 'Meta' || key === 'AltGraph' || key === 'OS';
  }

  /* 是否为"不参与打字"的功能键：F1–F12 / CapsLock / Tab */
  function isDoubleTapKey(key) {
    if (key === 'CapsLock' || key === 'Tab') return true;
    return /^F([1-9]|1[0-2])$/.test(key ? String(key) : '');
  }

  /* 修饰键的显示短名（用于双击键文案） */
  function modifierLabel(key) {
    if (key === 'Control') return 'Ctrl';
    if (key === 'Meta' || key === 'OS') return 'Win';
    if (key === 'AltGraph') return 'AltGr';
    return key;
  }

  /* 双击键的显示文案：如「双击 Alt」「双击 F5」「双击 CapsLock」「双击 Tab」
     （词条 set.hotkeyDoubleTap 内用 %s 占位；存储值仍是中文规范「双击 Alt」，
      见 displayHotkey 的说明） */
  function doubleTapLabel(key) {
    var name = isModifierKey(key) ? modifierLabel(key) : key;
    return tf('set.hotkeyDoubleTap', name);
  }

  /* 存储值 → 显示文案：globalHotkey 的存储格式恒为中文规范
     （组合键「Alt+C」或双击键「双击 Alt」，宿主据此解析），
     显示时按当前语言本地化——中文直接显示，其它语言用词条模板重建。
     例：en「Double-tap Alt」/ ja「Alt を 2 回」/ ko「Alt 두 번」。 */
  function displayHotkey(value) {
    var spec = (value === null || value === undefined) ? '' : String(value);
    if (spec.indexOf(DOUBLE_KEY_PREFIX) !== 0) return spec;   /* 组合键：原样显示 */
    var name = spec.substring(DOUBLE_KEY_PREFIX.length);
    if (!name) return spec;
    return tf('set.hotkeyDoubleTap', name);
  }

  /* 主键名归一：单字符大写（c → C）；少数常用键映射为短名 */
  function mainKeyName(key) {
    if (!key) return '';
    if (key.length === 1) return key.toUpperCase();
    var map = {
      ' ': 'Space', 'Spacebar': 'Space',
      'ArrowUp': 'Up', 'ArrowDown': 'Down', 'ArrowLeft': 'Left', 'ArrowRight': 'Right'
    };
    return map[key] ? map[key] : key;
  }

  /* 事件是否携带至少一个修饰键 */
  function hasModifier(event) {
    return !!(event && (event.ctrlKey || event.altKey || event.shiftKey || event.metaKey));
  }

  /* 由修饰键状态 + 主键名拼出组合键字符串（形如 Ctrl+Alt+K、Alt+C） */
  function buildCombo(event, name) {
    var parts = [];
    if (event.ctrlKey) parts.push('Ctrl');
    if (event.altKey) parts.push('Alt');
    if (event.shiftKey) parts.push('Shift');
    if (event.metaKey) parts.push('Win');
    parts.push(name);
    return parts.join('+');
  }

  function consume(event) {
    if (event) {
      if (event.preventDefault) event.preventDefault();
      if (event.stopPropagation) event.stopPropagation();
    }
  }

  /* 当前时间戳（毫秒）；不用 Date.now，兼容旧引擎 */
  function nowMs() {
    return (new Date()).getTime();
  }

  /* 录制轻提示：胶囊下方一行淡红小字，2 秒后自动消失 */
  function showRecordHint(text) {
    if (!hotkeyHintEl) return;
    hotkeyHintEl.textContent = text;
    hotkeyHintEl.hidden = false;
    if (hintTimer) { clearTimeout(hintTimer); hintTimer = null; }
    hintTimer = setTimeout(function () {
      hintTimer = null;
      if (hotkeyHintEl) { hotkeyHintEl.textContent = ''; hotkeyHintEl.hidden = true; }
    }, 2000);
  }

  function hideRecordHint() {
    if (hintTimer) { clearTimeout(hintTimer); hintTimer = null; }
    if (hotkeyHintEl) { hotkeyHintEl.textContent = ''; hotkeyHintEl.hidden = true; }
  }

  /* 开始录制：胶囊显示「按下快捷键…」，document 捕获阶段监听 keydown */
  function startRecording() {
    if (recording || !doc) return;
    recording = true;
    lastKey = null;
    lastKeyTime = 0;
    hideRecordHint();
    if (hotkeyPill) {
      hotkeyPill.textContent = t('set.hotkeyRec');
      hotkeyPill.classList.add('is-recording');
    }
    recordingHandler = function (event) { onRecordingKeyDown(event); };
    /* 捕获阶段：先于面板的 Esc 收起逻辑拿到按键 */
    doc.addEventListener('keydown', recordingHandler, true);
  }

  /* 结束录制（只解绑监听与样式，不改动 current） */
  function stopRecording() {
    if (!recording) return;
    recording = false;
    if (recordingHandler && doc && doc.removeEventListener) {
      doc.removeEventListener('keydown', recordingHandler, true);
    }
    recordingHandler = null;
    lastKey = null;
    lastKeyTime = 0;
    if (hotkeyPill) hotkeyPill.classList.remove('is-recording');
  }

  /* 录制中的按键处理 */
  function onRecordingKeyDown(event) {
    if (!recording) return;
    var key = event ? event.key : null;
    if (!key) { consume(event); return; }

    /* Esc：取消录制（不发任何消息，胶囊恢复原值） */
    if (key === 'Escape') {
      consume(event);
      stopRecording();
      hideRecordHint();
      render();
      return;
    }

    /* Backspace / Delete：清空（通知宿主空值，胶囊显示「未设置」） */
    if (key === 'Backspace' || key === 'Delete') {
      consume(event);
      clearHotkey();
      return;
    }

    var hasMod = hasModifier(event);

    /* 修饰键 / 不参与打字的键（F1–F12、CapsLock、Tab）：
       带其它修饰键时按组合键处理（如 Ctrl+F5）；否则用于双击识别 */
    if (isModifierKey(key) || isDoubleTapKey(key)) {
      if (hasMod && !isModifierKey(key)) {
        consume(event);
        finishRecording(buildCombo(event, mainKeyName(key)));
        return;
      }
      consume(event);
      var t = nowMs();
      if (lastKey === key && (t - lastKeyTime) <= DOUBLE_TAP_MS) {
        finishRecording(doubleTapLabel(key));
        return;
      }
      lastKey = key;
      lastKeyTime = t;
      return;
    }

    /* 普通字母 / 数字 / 其它可打印键：必须有修饰键，否则拒绝并轻提示 */
    var name = mainKeyName(key);
    if (!name) { consume(event); return; }
    if (!hasMod) {
      consume(event);
      showRecordHint(t('set.hotkeyHint'));
      return;
    }
    consume(event);
    finishRecording(buildCombo(event, name));
  }

  /* 完成录制：记录取值、清除错误与轻提示、通知宿主 */
  function finishRecording(value) {
    stopRecording();
    hideRecordHint();
    current.globalHotkey = value;
    current.hotkeyError = '';
    render();
    if (hostReady() && Host.post) Host.post('setSettings', { globalHotkey: value });
  }

  /* 清空：记录空值、清除错误、通知宿主 */
  function clearHotkey() {
    stopRecording();
    hideRecordHint();
    current.globalHotkey = '';
    current.hotkeyError = '';
    render();
    if (hostReady() && Host.post) Host.post('setSettings', { globalHotkey: '' });
  }

  /* 重置为默认快捷键 Alt+C（与宿主 AppSettings.DefaultGlobalHotkey 保持一致） */
  function resetHotkey() {
    if (recording) stopRecording();
    hideRecordHint();
    current.globalHotkey = 'Alt+C';
    current.hotkeyError = '';
    render();
    if (hostReady() && Host.post) Host.post('setSettings', { globalHotkey: 'Alt+C' });
  }

  /* ======================================================================
     五、宿主设置消息（订阅 Persist.onSettings）
     ====================================================================== */

  function onSettings(msg) {
    if (!msg) return;

    /* 语言以宿主回发为准（启动时为宿主读到的持久化值 / 系统默认值；
       与当前一致时不做任何事，避免无谓的重渲染） */
    if (typeof msg.language === 'string' && root.I18n && root.I18n.isSupported &&
        root.I18n.isSupported(msg.language) && root.I18n.getLanguage() !== msg.language) {
      root.I18n.setLanguage(msg.language);
    }

    if (msg.angleMode === 'deg' || msg.angleMode === 'rad') current.angleMode = msg.angleMode;
    if (msg.useGrouping === true || msg.useGrouping === false) current.useGrouping = msg.useGrouping;
    if (typeof msg.fontFamily === 'string') current.fontFamily = msg.fontFamily;
    if (msg.fontSize === 'sm' || msg.fontSize === 'md' || msg.fontSize === 'lg' || msg.fontSize === 'xl') current.fontSize = msg.fontSize;
    if (typeof msg.decimals === 'number') current.decimals = msg.decimals;
    if (msg.roundMode === 'round' || msg.roundMode === 'ceil' || msg.roundMode === 'floor') current.roundMode = msg.roundMode;
    /* 开机自启动以宿主回发的实际状态为准（注册表真实状态） */
    if (msg.startOnBoot === true || msg.startOnBoot === false) current.startOnBoot = msg.startOnBoot;

    /* 全局快捷键：以宿主回发为准（含空串 → 「未设置」） */
    if (typeof msg.globalHotkey === 'string') current.globalHotkey = msg.globalHotkey;
    /* 冲突提示：有则红字，宿主未回发（消失）则清除 */
    current.hotkeyError = msg.hotkeyError ? String(msg.hotkeyError) : '';

    render();
  }

  /* ======================================================================
     六、全局收起：Esc / 点击面板外部
     ====================================================================== */

  function onDocumentKeyDown(event) {
    if (!opened) return;
    if (event && event.key === 'Escape') {
      closePanel();
      if (event.preventDefault) event.preventDefault();
      if (event.stopPropagation) event.stopPropagation();
    }
  }

  function onDocumentMouseDown(event) {
    if (!opened) return;
    var target = event ? event.target : null;
    if (panel && isInside(panel, target)) return;       /* 面板内部：不收起 */
    if (trigger && isInside(trigger, target)) return;   /* 设置按钮：交给它自己切换 */
    closePanel();
  }

  /* ======================================================================
     七、初始化
     ====================================================================== */

  function bindAngleOption(opt) {
    onClick(opt.el, function () { chooseAngle(opt.value); });
  }

  function init() {
    if (!doc) return;

    panel = doc.getElementById('settings-card');
    if (!panel) return;   /* 页面上没有设置浮层：不做任何事 */

    trigger = doc.querySelector('[data-action="settings"]');
    closeButton = doc.getElementById('settings-close');
    groupingSwitch = doc.getElementById('settings-grouping');
    bootSwitch = doc.getElementById('settings-boot');
    hotkeyPill = doc.getElementById('settings-hotkey-key');
    hotkeyReset = doc.getElementById('settings-hotkey-reset');
    hotkeyErrorEl = doc.getElementById('settings-hotkey-error');
    hotkeyHintEl = doc.getElementById('settings-hotkey-hint');

    angleOptions = [];
    var degEl = doc.getElementById('settings-angle-deg');
    var radEl = doc.getElementById('settings-angle-rad');
    if (degEl) angleOptions.push({ el: degEl, value: 'deg' });
    if (radEl) angleOptions.push({ el: radEl, value: 'rad' });

    /* 触发按钮 / 关闭按钮 */
    onClick(trigger, function () { togglePanel(); });
    onClick(closeButton, function () { closePanel(); });

    /* 角度 / 弧度 */
    for (var i = 0; i < angleOptions.length; i++) bindAngleOption(angleOptions[i]);

    /* 两个开关 */
    onClick(groupingSwitch, function () { toggleGrouping(); });
    onClick(bootSwitch, function () { toggleBoot(); });
    if (groupingSwitch && groupingSwitch.addEventListener) {
      groupingSwitch.addEventListener('keydown', onSwitchKey(toggleGrouping));
    }
    if (bootSwitch && bootSwitch.addEventListener) {
      bootSwitch.addEventListener('keydown', onSwitchKey(toggleBoot));
    }

    /* 数字字体 / 字体大小 / 小数位数 / 舍入方式 */
    fontSelect = doc.getElementById('settings-font');
    decimalsSelect = doc.getElementById('settings-decimals');
    roundSelect = doc.getElementById('settings-round');
    if (fontSelect && fontSelect.addEventListener) {
      fontSelect.addEventListener('change', function () { chooseFont(fontSelect.value); });
    }
    if (decimalsSelect && decimalsSelect.addEventListener) {
      decimalsSelect.addEventListener('change', function () { chooseDecimals(decimalsSelect.value); });
    }
    if (roundSelect && roundSelect.addEventListener) {
      roundSelect.addEventListener('change', function () { chooseRound(roundSelect.value); });
    }

    fontSizeButtons = [];
    var sizeBtns = (doc.querySelectorAll ? doc.querySelectorAll('#settings-fontsize .seg-btn') : []) || [];
    for (var s = 0; s < sizeBtns.length; s++) {
      fontSizeButtons.push(sizeBtns[s]);
      (function (btn) {
        if (btn && btn.addEventListener) {
          btn.addEventListener('click', function () { chooseFontSize(btn.getAttribute('data-size')); });
        }
      })(sizeBtns[s]);
    }

    /* 全局快捷键组：取值录制 + 重置 */
    onClick(hotkeyPill, function () { startRecording(); });
    onClick(hotkeyReset, function () { resetHotkey(); });

    /* 全局收起 */
    if (doc.addEventListener) {
      doc.addEventListener('keydown', onDocumentKeyDown);
      doc.addEventListener('mousedown', onDocumentMouseDown);
    }

    /* 「关于」浮层：入口行 / 关闭按钮 / 三行链接（data-target 为稳定枚举） */
    aboutCard = doc.getElementById('about-card');
    aboutEntry = doc.getElementById('settings-about-entry');
    aboutClose = doc.getElementById('about-close');
    aboutVersionEl = doc.getElementById('about-version');

    onClick(aboutEntry, function () { openAbout(); });
    onClick(aboutClose, function () { closeAbout(); });

    var aboutLinks = (doc.querySelectorAll ? doc.querySelectorAll('.about-link') : []) || [];
    for (var k = 0; k < aboutLinks.length; k++) {
      (function (el) {
        var target = el.getAttribute ? el.getAttribute('data-target') : '';
        onClick(el, function () { onAboutLink(target); });
      })(aboutLinks[k]);
    }

    if (doc.addEventListener) {
      doc.addEventListener('keydown', onAboutKeyDown);
      doc.addEventListener('mousedown', onAboutMouseDown);
    }

    /* 版本号回包（宿主 → 页面） */
    if (Host && Host.on) Host.on('appInfo', onAppInfo);

    /* 语言下拉：胶囊切换开合 + 选项委托点击 + 点外部 / Esc 收起 */
    langPill = doc.getElementById('settings-language');
    langValueEl = doc.getElementById('settings-language-value');
    langMenu = doc.getElementById('settings-language-menu');

    onClick(langPill, function () { toggleLangMenu(); });
    if (langMenu && langMenu.addEventListener) {
      langMenu.addEventListener('click', function (event) {
        var el = event ? event.target : null;
        while (el && el !== langMenu) {
          if (el.getAttribute && el.getAttribute('data-lang')) {
            chooseLanguage(el.getAttribute('data-lang'));
            return;
          }
          el = el.parentNode || null;
        }
      });
    }
    if (doc.addEventListener) {
      doc.addEventListener('mousedown', onLangDocMouseDown);
      doc.addEventListener('keydown', onLangKeyDown, true);   /* 捕获：先于面板 Esc 收起处理 */
    }
    renderLangMenu();

    /* 语言切换 → 本模块重渲染（下拉当前值 / 快捷键胶囊 / 版本行） */
    if (root.I18n && root.I18n.onChange) root.I18n.onChange(onLanguageChanged);
    renderVersion();

    /* 跟随宿主回发的真实设置 */
    if (Persist && Persist.onSettings) Persist.onSettings(onSettings);

    /* 初始化回显（此时面板默认隐藏） */
    render();
  }

  /* ======================================================================
     八、对外 API（供其它任务或测试调用）
     ====================================================================== */

  root.SettingsPanel = {
    open: openPanel,
    close: closePanel,
    toggle: togglePanel,
    openAbout: openAbout,
    closeAbout: closeAbout,
    isAboutOpen: function () { return aboutOpened; }
  };

  if (doc && doc.readyState === 'loading') {
    doc.addEventListener('DOMContentLoaded', init);
  } else {
    init();
  }

})(typeof window !== 'undefined' ? window : this);