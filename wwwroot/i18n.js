/* ==========================================================================
   计算稿纸 · 多语言（i18n.js）
   --------------------------------------------------------------------------
   · 纯 JavaScript（ES5 风格：只用 var 与 function），零依赖，不使用 ES Module
   · 加载顺序：**最前**（i18n.js → bridge.js → calc-engine.js → app.js →
     tooltip.js → confirm.js → persist.js → settings.js → menu.js）——
     其余模块在初始化时即通过 I18n.t 取词，故必须最先加载
   · 职责：
       1) 内置四种语言词条：zh-CN（源语言）/ en / ja / ko；缺词回退中文
       2) 静态文案替换：HTML 上标注 data-i18n（textContent）、
          data-i18n-tip（data-tip，悬停气泡）、data-i18n-label（aria-label）
       3) 初始语言：宿主导航时带的 ?lang=xx（避免首帧闪中文）；
          浏览器预览 / 自测页无该参数时用默认中文
       4) 切换语言：I18n.setLanguage(code) 立即替换整页静态文案，
          并广播给各模块（I18n.onChange）重渲染动态文案（行、抽屉、状态栏等）
   · 语言取值仅四种：zh-CN / en / ja / ko（与宿主 Strings.cs 一致）
   · 语言下拉里的「中文 / English / 日本語 / 한국어」为各自语言的名称，
     本身不参与翻译（LANGUAGES 常量，供 settings.js 渲染下拉）
   ========================================================================== */

(function (root) {
  'use strict';

  var doc = root.document || null;

  /* 支持的语言（数组顺序 = 下拉里的顺序）；name 用各自语言书写，不翻译 */
  var LANGUAGES = [
    { code: 'zh-CN', name: '中文' },
    { code: 'en',    name: 'English' },
    { code: 'ja',    name: '日本語' },
    { code: 'ko',    name: '한국어' }
  ];

  /* 默认语言与回退语言（均为中文） */
  var DEFAULT_LANG = 'zh-CN';
  var FALLBACK_LANG = 'zh-CN';

  /* ======================================================================
     一、词条表
     ----------------------------------------------------------------------
     说明：zh-CN 为源语言（与既有界面文案逐字一致）；其余三种语言缺词时
     回退 zh-CN。新增文案时四张表同步补充（tests.html 有完整性校验）。
     ====================================================================== */

  var DICT = {

    /* ---------------------------- 简体中文（源） ---------------------------- */
    'zh-CN': {
      'app.name': '计算稿纸',

      /* 标题栏窗口按钮 */
      'win.pin': '窗口置顶',
      'win.unpin': '取消置顶',
      'win.min': '最小化',
      'win.close': '关闭',

      /* 底部功能栏 */
      'tool.settings': '设置',
      'tool.saveAs': '另存稿纸',
      'tool.open': '加载稿纸',
      'tool.new': '新建稿纸',
      'tool.delete': '清空稿纸',
      'tool.deleteOff': '如需清空内容，请点击左侧“新建稿纸”',
      'tool.lock': '锁定稿纸',
      'tool.unlock': '解锁稿纸',
      'tool.rename': '修改稿纸名称',
      'tool.copyImage': '复制为图片',

      /* 改名浮层 */
      'rename.title': '修改稿纸名称',
      'rename.placeholder': '输入稿纸名称',
      'rename.ok': '确定',
      'rename.cancel': '取消',

      /* 当前稿纸文件名行 */
      'file.prefix': '当前稿纸：',
      'file.temp': '未命名稿纸',
      'file.revealTip': '右键打开路径查看',

      /* 底部状态提示 */
      'status.saving': '正在保存…',
      'status.saved': '已自动保存',
      'status.saveFailed': '保存失败：',
      'status.loaded': '已加载',
      'status.savedTo': '已保存到',
      'status.new': '新建稿纸',
      'status.restored': '已恢复自动保存内容',
      'status.copyFailed': '复制失败：',
      'status.deleteFailed': '删除失败：',
      'status.openFailed': '加载稿纸失败',
      'status.hostError': '宿主错误',
      'status.unknown': '未知错误',

      /* 条格 */
      'row.placeholder': '计算公式',
      'row.copy': '双击复制',
      'row.copied': '已复制',
      'row.noteAdd': '添加备注',
      'row.noteEdit': '点击编辑备注',

      /* 计算引擎错误文案 */
      'err.divZero': '除数不能为 0',
      'err.factorial': '阶乘仅支持非负整数',
      'err.tooLarge': '结果过大，超出计算范围',
      'err.asinAcos': '反正弦/反余弦的输入需在 -1 到 1 之间',
      'err.logArg': '对数的真数必须大于 0',
      'err.logBase': '对数的底数必须大于 0 且不等于 1',
      'err.syntax': '表达式错误',
      'err.unknown': '无法计算',

      /* 运算菜单抽屉 */
      'drawer.title': '符号与函数',
      'drawer.hint': '排序中 · 拖动气泡调整本行顺序，拖动行首抓手或行尾空白调整整行',
      'drawer.reset': '重置',
      'drawer.save': '保存',
      'drawer.sort': '符号排序',
      'menu.tip': '运算符号',
      'menu.tipOpen': '菜单界面右键\n排序运算符号',

      /* 23 个运算气泡提示 */
      'chip.x2': '平方（^2）',
      'chip.x3': '立方（^3）',
      'chip.pow': '幂运算（如 2^5）',
      'chip.sqrt': '平方根 sqrt(x)',
      'chip.cbrt': 'cbrt(x) 立方根',
      'chip.sin': '正弦 sin(x)',
      'chip.cos': '余弦 cos(x)',
      'chip.tan': '正切 tan(x)',
      'chip.asin': '反正弦 asin(x)',
      'chip.acos': '反余弦 acos(x)',
      'chip.atan': '反正切 atan(x)',
      'chip.log': 'log(x) 10 底；log(b,x) 指定底数',
      'chip.ln': '自然对数 ln(x)',
      'chip.pi': '圆周率 π',
      'chip.e': '自然常数 e',
      'chip.percent': '百分号（50% = 0.5）；写在两个数之间则为取模',
      'chip.fact': '阶乘（如 5! = 120）',
      'chip.mod': 'mod(a,b) 取模（结果随除数）',
      'chip.rem': 'rem(a,b) 取余（结果随被除数）',
      'chip.abs': '绝对值 abs(x)',
      'chip.round': '四舍五入 round(x)',
      'chip.floor': '向下取整 floor(x)',
      'chip.ceil': '向上取整 ceil(x)',

      /* 设置面板 */
      'set.title': '设置',
      'set.close': '关闭设置',
      'set.angle': '三角函数',
      'set.deg': '角度',
      'set.rad': '弧度',
      'set.grouping': '结果千分位',
      'set.font': '数字字体',
      'set.fontSize': '字体大小',
      'set.sizeSm': '小',
      'set.sizeMd': '中',
      'set.sizeLg': '大',
      'set.sizeXl': '特大',
      'set.decimals': '小数位数',
      'set.decAuto': '不限制',
      'set.round': '舍入方式',
      'set.roundRound': '四舍五入',
      'set.roundCeil': '向上取整',
      'set.roundFloor': '向下取整',
      'set.boot': '开机自启动',
      'set.hotkey': '全局快捷键',
      'set.hotkeyUnset': '未设置',
      'set.hotkeyRec': '按下快捷键…',
      'set.hotkeyReset': '重置',
      'set.hotkeyResetTip': '重置为 Alt+C',
      'set.hotkeyTip': '点击后按下新的快捷键',
      'set.hotkeyHint': '需配合修饰键，或双击修饰键/功能键',
      'set.hotkeyDoubleTap': '双击 %s',
      'set.appOnly': '开机自启动仅在应用内可用',
      'set.language': '语言',

      /* 「关于」卡片 */
      'about.title': '关于',
      'about.close': '关闭',
      'about.version': '版本',
      'about.repo': '开源地址',
      'about.repoSub': 'GitHub 仓库',
      'about.update': '检查更新',
      'about.updateSub': '查看最新版本',
      'about.feedback': '问题反馈',
      'about.feedbackSub': '提交 Issue',
      'about.appOnly': '仅在应用内可用',

      /* 应用内确认弹窗 */
      'cf.cancel': '取消',
      'cf.delete': '确认清空',
      'cf.deleteTitle': '清空稿纸',
      'cf.deleteMsg': '确定清空当前稿纸内容吗？清空前的稿纸仍保留在稿纸列表中。',
      'cf.newTitle': '新建稿纸',
      'cf.newMsg': '当前为临时稿纸，内容未另存，将会被清空！',
      'cf.saveAs': '另存为',
      'cf.stillNew': '仍然新建',
      'cf.openTitle': '加载稿纸',
      'cf.stillOpen': '仍然加载',

      /* 计算历史侧栏 */
      'hist.title': '稿纸列表',
      'hist.empty': '暂无稿纸',
      'hist.emptyHint': '算式停留片刻后会自动记入这里',
      'hist.clear': '清空列表',
      'hist.clearTitle': '清空稿纸列表',
      'hist.clearMsg': '确定清空全部稿纸记录吗？此操作不可撤销。',
      'hist.clearConfirm': '清空',
      'hist.delete': '删除这张稿纸',
      'hist.collapse': '收起列表',
      'hist.expand': '展开列表',
      'hist.today': '今天',
      'hist.yesterday': '昨天',
      'hist.monthDay': '{0}月{1}日',
      'hist.missing': '这张稿纸不存在（可能已被删除）',
      'hist.loaded': '已打开稿纸',
      'hist.copyImageOk': '已复制为图片',
      'notepad.new': '新建记事本',
      'notepad.title': '记事本',
      'note.placeholder': '在这里记录文字，可粘贴图片…',
      'list.all': '全部',
      'list.paper': '稿纸',
      'list.note': '记事本',
      'list.split': '上下分栏',
      'search.title': '全局查找',
      'search.placeholder': '查找全部内容（* 通配 / 正则）',
      'search.invalid': '查找表达式无效',
      'export.title': '导出记事本',
      'export.md': 'Markdown（图片内嵌）',
      'export.html': 'HTML 网页',
      'export.png': 'PNG 图片',
      'export.txt': '纯文本',
      'exported': '已导出文件'
    },

    /* ------------------------------- English ------------------------------- */
    'en': {
      'app.name': 'CalcPaper',

      'win.pin': 'Pin on top',
      'win.unpin': 'Unpin',
      'win.min': 'Minimize',
      'win.close': 'Close',

      'tool.settings': 'Settings',
      'tool.saveAs': 'Save As',
      'tool.open': 'Open',
      'tool.new': 'New',
      'tool.delete': 'Clear paper',
      'tool.deleteOff': 'To clear the content, click “New” on the left',
      'tool.lock': 'Lock paper',
      'tool.unlock': 'Unlock paper',
      'tool.rename': 'Rename paper',
      'tool.copyImage': 'Copy as image',

      /* Rename dialog */
      'rename.title': 'Rename paper',
      'rename.placeholder': 'Paper name',
      'rename.ok': 'OK',
      'rename.cancel': 'Cancel',

      'file.prefix': 'Paper: ',
      'file.temp': 'Untitled',
      'file.revealTip': 'Right-click to show in folder',

      'status.saving': 'Saving…',
      'status.saved': 'Auto-saved',
      'status.saveFailed': 'Save failed: ',
      'status.loaded': 'Loaded',
      'status.savedTo': 'Saved to',
      'status.new': 'New paper',
      'status.restored': 'Restored autosave',
      'status.copyFailed': 'Copy failed: ',
      'status.deleteFailed': 'Delete failed: ',
      'status.openFailed': 'Failed to open the paper',
      'status.hostError': 'Host error',
      'status.unknown': 'Unknown error',

      'row.placeholder': 'Formula',
      'row.copy': 'Double-click to copy',
      'row.copied': 'Copied',
      'row.noteAdd': 'Add note',
      'row.noteEdit': 'Click to edit note',

      'err.divZero': 'Cannot divide by zero',
      'err.factorial': 'Factorial requires a non-negative integer',
      'err.tooLarge': 'Result is too large to compute',
      'err.asinAcos': 'asin/acos input must be between -1 and 1',
      'err.logArg': 'Logarithm argument must be greater than 0',
      'err.logBase': 'Logarithm base must be greater than 0 and not 1',
      'err.syntax': 'Expression error',
      'err.unknown': 'Cannot compute',

      'drawer.title': 'Symbols & Functions',
      'drawer.hint': 'Sorting · Drag a chip to reorder within the row; drag the row handle or the blank end to move the row',
      'drawer.reset': 'Reset',
      'drawer.save': 'Save',
      'drawer.sort': 'Sort symbols',
      'menu.tip': 'Symbols',
      'menu.tipOpen': 'Right-click for menu\nSort symbols',

      'chip.x2': 'Square (^2)',
      'chip.x3': 'Cube (^3)',
      'chip.pow': 'Power (e.g. 2^5)',
      'chip.sqrt': 'Square root sqrt(x)',
      'chip.cbrt': 'cbrt(x) cube root',
      'chip.sin': 'Sine sin(x)',
      'chip.cos': 'Cosine cos(x)',
      'chip.tan': 'Tangent tan(x)',
      'chip.asin': 'Arcsine asin(x)',
      'chip.acos': 'Arccosine acos(x)',
      'chip.atan': 'Arctangent atan(x)',
      'chip.log': 'log(x) base 10; log(b,x) with base',
      'chip.ln': 'Natural log ln(x)',
      'chip.pi': 'Pi π',
      'chip.e': "Euler's number e",
      'chip.percent': 'Percent (50% = 0.5); between two numbers = modulo',
      'chip.fact': 'Factorial (e.g. 5! = 120)',
      'chip.mod': 'mod(a,b) modulo (sign of divisor)',
      'chip.rem': 'rem(a,b) remainder (sign of dividend)',
      'chip.abs': 'Absolute value abs(x)',
      'chip.round': 'Round round(x)',
      'chip.floor': 'Floor floor(x)',
      'chip.ceil': 'Ceiling ceil(x)',

      'set.title': 'Settings',
      'set.close': 'Close settings',
      'set.angle': 'Trigonometry',
      'set.deg': 'Degrees',
      'set.rad': 'Radians',
      'set.grouping': 'Thousands separator',
      'set.font': 'Number font',
      'set.fontSize': 'Font size',
      'set.sizeSm': 'S',
      'set.sizeMd': 'M',
      'set.sizeLg': 'L',
      'set.sizeXl': 'XL',
      'set.decimals': 'Decimals',
      'set.decAuto': 'Auto',
      'set.round': 'Rounding',
      'set.roundRound': 'Half up',
      'set.roundCeil': 'Ceiling',
      'set.roundFloor': 'Floor',
      'set.boot': 'Launch at startup',
      'set.hotkey': 'Global hotkey',
      'set.hotkeyUnset': 'Not set',
      'set.hotkeyRec': 'Press keys…',
      'set.hotkeyReset': 'Reset',
      'set.hotkeyResetTip': 'Reset to Alt+C',
      'set.hotkeyTip': 'Click, then press a new shortcut',
      'set.hotkeyHint': 'Use a modifier key, or double-tap a modifier/function key',
      'set.hotkeyDoubleTap': 'Double-tap %s',
      'set.appOnly': 'Launch at startup is available only in the app',
      'set.language': 'Language',

      'about.title': 'About',
      'about.close': 'Close',
      'about.version': 'Version',
      'about.repo': 'Open source',
      'about.repoSub': 'GitHub repository',
      'about.update': 'Check for updates',
      'about.updateSub': 'View latest release',
      'about.feedback': 'Report an issue',
      'about.feedbackSub': 'Submit an Issue',
      'about.appOnly': 'Available only in the app',

      'cf.cancel': 'Cancel',
      'cf.delete': 'Clear',
      'cf.deleteTitle': 'Clear paper',
      'cf.deleteMsg': 'Clear the current paper? The previous content stays in the paper list.',
      'cf.newTitle': 'New paper',
      'cf.newMsg': 'This is an untitled paper. Content that has not been saved as a file will be cleared!',
      'cf.saveAs': 'Save As',
      'cf.stillNew': 'Create new',
      'cf.openTitle': 'Open paper',
      'cf.stillOpen': 'Open anyway',

      /* History panel */
      'hist.title': 'Paper list',
      'hist.empty': 'No papers yet',
      'hist.emptyHint': 'Expressions are saved here after a short pause',
      'hist.clear': 'Clear list',
      'hist.clearTitle': 'Clear paper list',
      'hist.clearMsg': 'Clear all papers? This cannot be undone.',
      'hist.clearConfirm': 'Clear',
      'hist.delete': 'Delete this paper',
      'hist.collapse': 'Collapse list',
      'hist.expand': 'Expand list',
      'hist.today': 'Today',
      'hist.yesterday': 'Yesterday',
      'hist.monthDay': '{1}/{0}',
      'hist.missing': 'This paper no longer exists (it may have been deleted)',
      'hist.loaded': 'Paper opened',
      'hist.copyImageOk': 'Image copied',
      'notepad.new': 'New note',
      'notepad.title': 'Notepad',
      'note.placeholder': 'Write notes here, paste images…',
      'list.all': 'All',
      'list.paper': 'Papers',
      'list.note': 'Notes',
      'list.split': 'Split view',
      'search.title': 'Search all',
      'search.placeholder': 'Search all content (* wildcard / regex)',
      'search.invalid': 'Invalid search expression',
      'export.title': 'Export note',
      'export.md': 'Markdown (embedded images)',
      'export.html': 'HTML document',
      'export.png': 'PNG image',
      'export.txt': 'Plain text',
      'exported': 'File exported'
    },

    /* -------------------------------- 日本語 -------------------------------- */
    'ja': {
      'app.name': 'CalcPaper',

      'win.pin': '常に手前に表示',
      'win.unpin': '最前面の固定を解除',
      'win.min': '最小化',
      'win.close': '閉じる',

      'tool.settings': '設定',
      'tool.saveAs': '名前を付けて保存',
      'tool.open': '開く',
      'tool.new': '新規作成',
      'tool.delete': '稿紙を消去',
      'tool.deleteOff': '内容を消去するには、左の「新規作成」をクリックしてください',
      'tool.lock': '稿紙をロック',
      'tool.unlock': 'ロック解除',
      'tool.rename': '稿紙名を変更',
      'tool.copyImage': '画像としてコピー',

      /* 名称変更ダイアログ */
      'rename.title': '稿紙名を変更',
      'rename.placeholder': '稿紙名を入力',
      'rename.ok': 'OK',
      'rename.cancel': 'キャンセル',

      'file.prefix': '稿紙：',
      'file.temp': '無題の稿紙',
      'file.revealTip': '右クリックでフォルダーに表示',

      'status.saving': '保存中…',
      'status.saved': '自動保存しました',
      'status.saveFailed': '保存に失敗しました：',
      'status.loaded': '読み込みました',
      'status.savedTo': '保存しました：',
      'status.new': '新規作成しました',
      'status.restored': '自動保存を復元しました',
      'status.copyFailed': 'コピーに失敗しました：',
      'status.deleteFailed': '削除に失敗しました：',
      'status.openFailed': '稿紙の読み込みに失敗しました',
      'status.hostError': 'ホストエラー',
      'status.unknown': '不明なエラー',

      'row.placeholder': '計算式を入力',
      'row.copy': 'ダブルクリックでコピー',
      'row.copied': 'コピーしました',
      'row.noteAdd': 'メモを追加',
      'row.noteEdit': 'クリックしてメモを編集',

      'err.divZero': '0 で割ることはできません',
      'err.factorial': '階乗は非負の整数のみ対応しています',
      'err.tooLarge': '計算結果が大きすぎます',
      'err.asinAcos': 'asin/acos の入力は -1 から 1 の範囲で指定してください',
      'err.logArg': '対数の真数は 0 より大きい必要があります',
      'err.logBase': '対数の底は 0 より大きく、1 以外である必要があります',
      'err.syntax': '式が正しくありません',
      'err.unknown': '計算できません',

      'drawer.title': '記号と関数',
      'drawer.hint': '並べ替え中 · バブルをドラッグして行内を並べ替え、行頭のハンドルまたは行末の余白をドラッグして行を移動',
      'drawer.reset': 'リセット',
      'drawer.save': '保存',
      'drawer.sort': '記号の並べ替え',
      'menu.tip': '演算記号',
      'menu.tipOpen': 'メニューを右クリック\n記号の並べ替え',

      'chip.x2': '平方（^2）',
      'chip.x3': '立方（^3）',
      'chip.pow': 'べき乗（例 2^5）',
      'chip.sqrt': '平方根 sqrt(x)',
      'chip.cbrt': 'cbrt(x) 立方根',
      'chip.sin': '正弦 sin(x)',
      'chip.cos': '余弦 cos(x)',
      'chip.tan': '正接 tan(x)',
      'chip.asin': '逆正弦 asin(x)',
      'chip.acos': '逆余弦 acos(x)',
      'chip.atan': '逆正接 atan(x)',
      'chip.log': 'log(x) は 10 を底とし、log(b,x) で底を指定',
      'chip.ln': '自然対数 ln(x)',
      'chip.pi': '円周率 π',
      'chip.e': '自然対数の底 e',
      'chip.percent': '百分率（50% = 0.5）。2 つの数の間では剰余',
      'chip.fact': '階乗（例 5! = 120）',
      'chip.mod': 'mod(a,b) 剰余（符号は除数に従う）',
      'chip.rem': 'rem(a,b) 余り（符号は被除数に従う）',
      'chip.abs': '絶対値 abs(x)',
      'chip.round': '四捨五入 round(x)',
      'chip.floor': '切り捨て floor(x)',
      'chip.ceil': '切り上げ ceil(x)',

      'set.title': '設定',
      'set.close': '設定を閉じる',
      'set.angle': '三角関数',
      'set.deg': '度数法',
      'set.rad': '弧度法',
      'set.grouping': '桁区切り',
      'set.font': '数字フォント',
      'set.fontSize': '文字サイズ',
      'set.sizeSm': '小',
      'set.sizeMd': '中',
      'set.sizeLg': '大',
      'set.sizeXl': '特大',
      'set.decimals': '小数桁数',
      'set.decAuto': '制限なし',
      'set.round': '丸め方法',
      'set.roundRound': '四捨五入',
      'set.roundCeil': '切り上げ',
      'set.roundFloor': '切り捨て',
      'set.boot': 'スタートアップで起動',
      'set.hotkey': 'グローバルホットキー',
      'set.hotkeyUnset': '未設定',
      'set.hotkeyRec': 'キーを押してください…',
      'set.hotkeyReset': 'リセット',
      'set.hotkeyResetTip': 'Alt+C に戻す',
      'set.hotkeyTip': 'クリックして新しいキーを押してください',
      'set.hotkeyHint': '修飾キーと組み合わせるか、修飾キー/ファンクションキーを 2 回押してください',
      'set.hotkeyDoubleTap': '%s を 2 回',
      'set.appOnly': 'スタートアップ設定はアプリ内でのみ利用できます',
      'set.language': '言語',

      'about.title': 'このアプリについて',
      'about.close': '閉じる',
      'about.version': 'バージョン',
      'about.repo': 'オープンソース',
      'about.repoSub': 'GitHub リポジトリ',
      'about.update': '更新を確認',
      'about.updateSub': '最新版を見る',
      'about.feedback': '不具合の報告',
      'about.feedbackSub': 'Issue を送信',
      'about.appOnly': 'アプリ内でのみ利用できます',

      'cf.cancel': 'キャンセル',
      'cf.delete': '消去する',
      'cf.deleteTitle': '稿紙を消去',
      'cf.deleteMsg': '現在の稿紙を消去しますか？消去前の内容は稿紙一覧に残ります。',
      'cf.newTitle': '新規作成',
      'cf.newMsg': '一時稿紙のため、保存されていない内容は消去されます。',
      'cf.saveAs': '名前を付けて保存',
      'cf.stillNew': '新規作成する',
      'cf.openTitle': '稿紙を開く',
      'cf.stillOpen': '開く',

      /* 計算履歴パネル */
      'hist.title': '稿紙一覧',
      'hist.empty': '稿紙はまだありません',
      'hist.emptyHint': '式を入力してしばらく待つと、ここに記録されます',
      'hist.clear': '一覧を消去',
      'hist.clearTitle': '稿紙一覧を消去',
      'hist.clearMsg': 'すべての稿紙を消去しますか？この操作は元に戻せません。',
      'hist.clearConfirm': '消去',
      'hist.delete': 'この稿紙を削除',
      'hist.collapse': '一覧を閉じる',
      'hist.expand': '一覧を開く',
      'hist.today': '今日',
      'hist.yesterday': '昨日',
      'hist.monthDay': '{0}月{1}日',
      'hist.missing': 'この稿紙は存在しません（削除された可能性があります）',
      'hist.loaded': '稿紙を開きました',
      'hist.copyImageOk': '画像をコピーしました',
      'notepad.new': '新しいノート',
      'notepad.title': 'ノート',
      'note.placeholder': 'ここにメモを入力（画像も貼り付け可）…',
      'list.all': 'すべて',
      'list.paper': '稿紙',
      'list.note': 'ノート',
      'list.split': '上下分割',
      'search.title': '全体検索',
      'search.placeholder': 'すべての内容を検索（* ワイルドカード / 正規表現）',
      'search.invalid': '検索式が無効です',
      'export.title': 'ノートを書き出す',
      'export.md': 'Markdown（画像埋め込み）',
      'export.html': 'HTML ファイル',
      'export.png': 'PNG 画像',
      'export.txt': 'テキスト',
      'exported': 'ファイルを書き出しました'
    },

    /* -------------------------------- 한국어 -------------------------------- */
    'ko': {
      'app.name': 'CalcPaper',

      'win.pin': '항상 위에 고정',
      'win.unpin': '고정 해제',
      'win.min': '최소화',
      'win.close': '닫기',

      'tool.settings': '설정',
      'tool.saveAs': '다른 이름으로 저장',
      'tool.open': '열기',
      'tool.new': '새로 만들기',
      'tool.delete': '노트 비우기',
      'tool.deleteOff': '내용을 지우려면 왼쪽의 “새로 만들기”를 클릭하세요',
      'tool.lock': '노트 잠금',
      'tool.unlock': '잠금 해제',
      'tool.rename': '노트 이름 변경',
      'tool.copyImage': '이미지로 복사',

      /* 이름 변경 대화상자 */
      'rename.title': '노트 이름 변경',
      'rename.placeholder': '노트 이름 입력',
      'rename.ok': '확인',
      'rename.cancel': '취소',

      'file.prefix': '노트: ',
      'file.temp': '제목 없는 노트',
      'file.revealTip': '마우스 오른쪽 버튼으로 폴더 열기',

      'status.saving': '저장 중…',
      'status.saved': '자동 저장됨',
      'status.saveFailed': '저장 실패: ',
      'status.loaded': '불러옴',
      'status.savedTo': '저장 위치:',
      'status.new': '새로 만들었습니다',
      'status.restored': '자동 저장을 복원했습니다',
      'status.copyFailed': '복사 실패: ',
      'status.deleteFailed': '삭제 실패: ',
      'status.openFailed': '노트 불러오기 실패',
      'status.hostError': '호스트 오류',
      'status.unknown': '알 수 없는 오류',

      'row.placeholder': '수식 입력',
      'row.copy': '두 번 클릭하여 복사',
      'row.copied': '복사됨',
      'row.noteAdd': '메모 추가',
      'row.noteEdit': '클릭하여 메모 편집',

      'err.divZero': '0으로 나눌 수 없습니다',
      'err.factorial': '팩토리얼은 음이 아닌 정수만 지원합니다',
      'err.tooLarge': '결과가 너무 큽니다',
      'err.asinAcos': 'asin/acos 입력은 -1에서 1 사이여야 합니다',
      'err.logArg': '로그의 진수는 0보다 커야 합니다',
      'err.logBase': '로그의 밑은 0보다 크고 1이 아니어야 합니다',
      'err.syntax': '수식 오류',
      'err.unknown': '계산할 수 없습니다',

      'drawer.title': '기호와 함수',
      'drawer.hint': '정렬 중 · 버블을 끌어 행 안에서 순서를 바꾸고, 행 머리 핸들이나 행 끝 여백을 끌어 행을 이동하세요',
      'drawer.reset': '초기화',
      'drawer.save': '저장',
      'drawer.sort': '기호 정렬',
      'menu.tip': '연산 기호',
      'menu.tipOpen': '오른쪽 클릭 메뉴\n기호 정렬',

      'chip.x2': '제곱(^2)',
      'chip.x3': '세제곱(^3)',
      'chip.pow': '거듭제곱(예: 2^5)',
      'chip.sqrt': '제곱근 sqrt(x)',
      'chip.cbrt': 'cbrt(x) 세제곱근',
      'chip.sin': '사인 sin(x)',
      'chip.cos': '코사인 cos(x)',
      'chip.tan': '탄젠트 tan(x)',
      'chip.asin': '아크사인 asin(x)',
      'chip.acos': '아크코사인 acos(x)',
      'chip.atan': '아크탄젠트 atan(x)',
      'chip.log': 'log(x)는 밑 10, log(b,x)는 밑 지정',
      'chip.ln': '자연로그 ln(x)',
      'chip.pi': '원주율 π',
      'chip.e': '자연상수 e',
      'chip.percent': '퍼센트(50% = 0.5), 두 수 사이에서는 나머지',
      'chip.fact': '팩토리얼(예: 5! = 120)',
      'chip.mod': 'mod(a,b) 나머지(부호는 제수 기준)',
      'chip.rem': 'rem(a,b) 나머지(부호는 피제수 기준)',
      'chip.abs': '절댓값 abs(x)',
      'chip.round': '반올림 round(x)',
      'chip.floor': '내림 floor(x)',
      'chip.ceil': '올림 ceil(x)',

      'set.title': '설정',
      'set.close': '설정 닫기',
      'set.angle': '삼각함수',
      'set.deg': '도',
      'set.rad': '라디안',
      'set.grouping': '천 단위 구분',
      'set.font': '숫자 글꼴',
      'set.fontSize': '글자 크기',
      'set.sizeSm': '소',
      'set.sizeMd': '중',
      'set.sizeLg': '대',
      'set.sizeXl': '특대',
      'set.decimals': '소수 자릿수',
      'set.decAuto': '제한 없음',
      'set.round': '반올림 방식',
      'set.roundRound': '반올림',
      'set.roundCeil': '올림',
      'set.roundFloor': '내림',
      'set.boot': '시작 시 자동 실행',
      'set.hotkey': '전역 단축키',
      'set.hotkeyUnset': '설정 안 함',
      'set.hotkeyRec': '키를 누르세요…',
      'set.hotkeyReset': '초기화',
      'set.hotkeyResetTip': 'Alt+C로 초기화',
      'set.hotkeyTip': '클릭한 뒤 새 단축키를 누르세요',
      'set.hotkeyHint': '보조 키와 함께 누르거나 보조 키/기능 키를 두 번 누르세요',
      'set.hotkeyDoubleTap': '%s 두 번',
      'set.appOnly': '시작 시 자동 실행은 앱에서만 사용할 수 있습니다',
      'set.language': '언어',

      'about.title': '정보',
      'about.close': '닫기',
      'about.version': '버전',
      'about.repo': '오픈 소스',
      'about.repoSub': 'GitHub 저장소',
      'about.update': '업데이트 확인',
      'about.updateSub': '최신 버전 보기',
      'about.feedback': '문제 신고',
      'about.feedbackSub': '이슈 제출',
      'about.appOnly': '앱에서만 사용할 수 있습니다',

      'cf.cancel': '취소',
      'cf.delete': '지우기',
      'cf.deleteTitle': '노트 비우기',
      'cf.deleteMsg': '현재 노트를 비우시겠습니까? 비우기 전의 노트는 노트 목록에 남아 있습니다.',
      'cf.newTitle': '새로 만들기',
      'cf.newMsg': '임시 노트입니다. 파일로 저장하지 않은 내용은 지워집니다!',
      'cf.saveAs': '다른 이름으로 저장',
      'cf.stillNew': '새로 만들기',
      'cf.openTitle': '노트 열기',
      'cf.stillOpen': '계속 열기',

      /* 계산 기록 패널 */
      'hist.title': '노트 목록',
      'hist.empty': '노트가 없습니다',
      'hist.emptyHint': '식을 입력하고 잠시 기다리면 여기에 저장됩니다',
      'hist.clear': '목록 지우기',
      'hist.clearTitle': '노트 목록 지우기',
      'hist.clearMsg': '모든 노트를 지우시겠습니까? 되돌릴 수 없습니다.',
      'hist.clearConfirm': '지우기',
      'hist.delete': '이 노트 삭제',
      'hist.collapse': '목록 접기',
      'hist.expand': '목록 펼치기',
      'hist.today': '오늘',
      'hist.yesterday': '어제',
      'hist.monthDay': '{0}월 {1}일',
      'hist.missing': '이 노트는 존재하지 않습니다(삭제되었을 수 있습니다)',
      'hist.loaded': '노트를 열었습니다',
      'hist.copyImageOk': '이미지가 복사되었습니다',
      'notepad.new': '새 노트',
      'notepad.title': '노트',
      'note.placeholder': '여기에 내용을 입력하세요. 이미지도 붙여넣을 수 있습니다…',
      'list.all': '전체',
      'list.paper': '노트지',
      'list.note': '노트',
      'list.split': '상하 분할',
      'search.title': '전체 검색',
      'search.placeholder': '모든 내용 검색 (* 와일드카드 / 정규식)',
      'search.invalid': '검색식이 올바르지 않습니다',
      'export.title': '노트 내보내기',
      'export.md': 'Markdown (이미지 포함)',
      'export.html': 'HTML 문서',
      'export.png': 'PNG 이미지',
      'export.txt': '텍스트',
      'exported': '파일을 내보냈습니다'
    }
  };

  /* ======================================================================
     二、状态
     ====================================================================== */

  /* 当前语言（初始由 ?lang= 决定，缺省中文） */
  var current = DEFAULT_LANG;

  /* 语言变化订阅者（各模块注册，用于重渲染动态文案） */
  var listeners = [];

  /* ======================================================================
     三、取词
     ====================================================================== */

  function isSupported(code) {
    for (var i = 0; i < LANGUAGES.length; i++) {
      if (LANGUAGES[i].code === code) return true;
    }
    return false;
  }

  function getLanguage() {
    return current;
  }

  /* 取词：当前语言 → 回退中文 → 缺省值/key 本身 */
  function t(key, fallback) {
    if (key === null || key === undefined) return '';
    var k = String(key);

    var table = DICT[current];
    var s = table ? table[k] : undefined;
    if (s === undefined || s === null) {
      var base = DICT[FALLBACK_LANG];
      s = base ? base[k] : undefined;
    }
    if (s === undefined || s === null) {
      return (fallback === undefined) ? k : fallback;
    }
    return s;
  }

  /* 模板取词：把词条里的 %s 依次替换为参数（支持 1~2 个参数） */
  function tf(key, a, b) {
    var s = t(key);
    s = String(s).replace('%s', (a === null || a === undefined) ? '' : String(a));
    if (b !== undefined) {
      s = s.replace('%s', (b === null || b === undefined) ? '' : String(b));
    }
    return s;
  }

  /* ======================================================================
     四、静态文案替换
     ----------------------------------------------------------------------
     · data-i18n       → textContent
     · data-i18n-tip   → data-tip（悬停气泡文案）
     · data-i18n-label → aria-label
     供 i18n 自身（初始化 / 切换语言）与各模块（自建节点后）调用。
     ====================================================================== */

  function applyAttr(selector, attr) {
    if (!doc || !doc.querySelectorAll) return;
    var list = doc.querySelectorAll(selector);
    for (var i = 0; i < list.length; i++) {
      var el = list[i];
      var key = el.getAttribute ? el.getAttribute(selector.replace(/^\[|\]$/g, '')) : null;
      if (!key) continue;
      var text = t(key);
      if (attr === 'text') {
        el.textContent = text;
      } else if (el.setAttribute) {
        el.setAttribute(attr, text);
      }
    }
  }

  /* 替换整页（或给定子树）上的静态文案 */
  function applyDom() {
    applyAttr('[data-i18n]', 'text');
    applyAttr('[data-i18n-tip]', 'data-tip');
    applyAttr('[data-i18n-label]', 'aria-label');
  }

  /* ======================================================================
     五、切换语言
     ----------------------------------------------------------------------
     setLanguage(code)：校验 → 记录 → 更新 <html lang> → 替换静态文案 →
     广播给订阅者（各模块重渲染动态文案）。宿主侧同步由 settings.js 负责
     （发 setSettings），本文件不直接与宿主通信。
     ====================================================================== */

  function setLanguage(code) {
    var next = (code && isSupported(code)) ? String(code) : DEFAULT_LANG;
    var changed = (next !== current);
    current = next;

    if (doc && doc.documentElement && doc.documentElement.setAttribute) {
      doc.documentElement.setAttribute('lang', current);
    }

    applyDom();

    for (var i = 0; i < listeners.length; i++) {
      try { listeners[i](current, changed); } catch (e) { /* 单个订阅者异常不影响其它 */ }
    }
    return changed;
  }

  /* 订阅语言变化，返回取消订阅函数 */
  function onChange(handler) {
    if (typeof handler !== 'function') return function () {};
    listeners.push(handler);
    return function off() {
      for (var i = 0; i < listeners.length; i++) {
        if (listeners[i] === handler) { listeners.splice(i, 1); break; }
      }
    };
  }

  /* ======================================================================
     六、初始语言：URL 上的 ?lang=xx（宿主导航时带上；浏览器预览缺省中文）
     ====================================================================== */

  function detectFromUrl() {
    try {
      var search = (root.location && root.location.search) ? String(root.location.search) : '';
      if (!search) return DEFAULT_LANG;
      var idx = search.indexOf('lang=');
      if (idx < 0) return DEFAULT_LANG;
      var rest = search.substring(idx + 5);
      var end = rest.indexOf('&');
      if (end >= 0) rest = rest.substring(0, end);
      try { rest = decodeURIComponent(rest); } catch (e) { /* 用原值 */ }
      return isSupported(rest) ? rest : DEFAULT_LANG;
    } catch (e) {
      return DEFAULT_LANG;
    }
  }

  /* ======================================================================
     七、导出与初始化
     ====================================================================== */

  root.I18n = {
    t: t,
    tf: tf,
    getLanguage: getLanguage,
    setLanguage: setLanguage,
    onChange: onChange,
    applyDom: applyDom,
    isSupported: isSupported,
    LANGUAGES: LANGUAGES,
    DEFAULT_LANG: DEFAULT_LANG,
    /* 供自测页校验四张词条表的 key 集合是否一致 */
    _dict: DICT
  };

  current = detectFromUrl();
  if (doc) {
    if (doc.documentElement && doc.documentElement.setAttribute) {
      doc.documentElement.setAttribute('lang', current);
    }
    if (doc.readyState === 'loading') {
      doc.addEventListener('DOMContentLoaded', function () { applyDom(); });
    } else {
      applyDom();
    }
  }

})(typeof window !== 'undefined' ? window : this);