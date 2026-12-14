/**
 * SinNote 表格类 Excel 动态公式引擎与交互层
 *
 * 支持：
 * - 单元格引用（A1、B2、$B$2）、区域引用（B2:G2、A1:C5）、方向关键字（LEFT/RIGHT/ABOVE/BELOW/ROW/COL）
 * - 完整运算符：+ - * / ^ % & 括号及比较运算（= != <> < <= > >=）
 * - 丰富函数：SUM / AVERAGE(AVG) / COUNT / COUNTA / COUNTBLANK / MIN / MAX / MEDIAN / PRODUCT /
 *   STDEV / STDEVP / VAR / VARP / SUMIF / COUNTIF / AVERAGEIF /
 *   IF / IFS / AND / OR / NOT / IFERROR /
 *   ABS / ROUND / ROUNDUP / ROUNDDOWN / FLOOR / CEILING / INT / TRUNC / MOD / SQRT / POWER(POW) / PI / SIGN / LOG / LN / EXP /
 *   LEN / CONCAT(CONCATENATE) / UPPER / LOWER / TRIM / LEFT(s,n) / RIGHT(s,n) / MID(s,start,len)
 * - 链式公式依赖自动重算 + 循环引用检测（#CYCLE!）
 * - 持久化：通过 td/th 的 data-formula 属性随笔记 HTML 一起保存与恢复（兼容 WebDAV 备份）
 */
(function () {
  'use strict';

  // ==================== 1. 工具函数：坐标转换与数值解析 ====================

  function colIndexToLetter(index) {
    let n = index;
    let s = '';
    while (n >= 0) {
      s = String.fromCharCode((n % 26) + 65) + s;
      n = Math.floor(n / 26) - 1;
    }
    return s;
  }

  function letterToColIndex(letters) {
    let idx = 0;
    const upper = letters.toUpperCase();
    for (let i = 0; i < upper.length; i++) {
      idx = idx * 26 + (upper.charCodeAt(i) - 64);
    }
    return idx - 1;
  }

  function cellAddress(row, col) {
    return colIndexToLetter(col) + String(row + 1);
  }

  function cellKey(row, col) {
    return row + ':' + col;
  }

  function parseCellRef(token) {
    const m = /^\$?([A-Za-z]{1,3})\$?(\d+)$/.exec(token);
    if (!m) return null;
    const col = letterToColIndex(m[1]);
    const row = parseInt(m[2], 10) - 1;
    if (row < 0 || col < 0) return null;
    return { row, col };
  }

  /**
   * 仅当单元格文本整体为合法数字或百分比时才解析为数值；
   * 避免将「须弥（33）」这类文本误解析为 33。
   */
  function parseStrictNumber(raw) {
    if (typeof raw === 'number') return Number.isFinite(raw) ? raw : null;
    if (typeof raw === 'boolean') return raw ? 1 : 0;
    if (raw === null || raw === undefined) return null;
    const s = String(raw).trim();
    if (!s) return null;
    const isPct = s.endsWith('%');
    const body = (isPct ? s.slice(0, -1).trim() : s).replace(/,/g, '');
    if (!/^[+-]?(\d+(\.\d+)?|\.\d+)(e[+-]?\d+)?$/i.test(body)) {
      return null;
    }
    const num = Number(body);
    if (!Number.isFinite(num)) return null;
    return isPct ? num / 100 : num;
  }

  function formatResult(val) {
    if (val === null || val === undefined) return '';
    if (typeof val === 'boolean') return val ? 'TRUE' : 'FALSE';
    if (typeof val === 'number') {
      if (!Number.isFinite(val)) return '#DIV/0!';
      if (Object.is(val, -0) || Math.abs(val) < 1e-12) return '0';
      const rounded = Number(val.toFixed(10));
      return String(rounded);
    }
    return String(val);
  }

  function isFormulaError(val) {
    return typeof val === 'string' && val.startsWith('#') && (val.endsWith('!') || val.endsWith('?'));
  }

  class FormulaError extends Error {
    constructor(code) {
      super(code);
      this.code = code;
    }
  }

  // ==================== 2. 词法分析器 ====================

  function tokenize(expr) {
    const tokens = [];
    let i = 0;
    const len = expr.length;

    while (i < len) {
      const ch = expr[i];

      if (/\s/.test(ch)) {
        i++;
        continue;
      }

      // 字符串字面量 "..." 或 '...'
      if (ch === '"' || ch === "'") {
        const quote = ch;
        i++;
        let str = '';
        while (i < len) {
          if (expr[i] === quote) {
            if (expr[i + 1] === quote) {
              str += quote;
              i += 2;
            } else {
              i++;
              break;
            }
          } else {
            str += expr[i++];
          }
        }
        tokens.push({ type: 'STRING', value: str });
        continue;
      }

      // 数字字面量
      if (/\d/.test(ch) || (ch === '.' && /\d/.test(expr[i + 1] || ''))) {
        let numStr = '';
        while (i < len && /[\d.]/.test(expr[i])) numStr += expr[i++];
        if (i < len && (expr[i] === 'e' || expr[i] === 'E')) {
          let exp = expr[i++];
          if (i < len && (expr[i] === '+' || expr[i] === '-')) exp += expr[i++];
          let digits = '';
          while (i < len && /\d/.test(expr[i])) digits += expr[i++];
          if (digits) numStr += exp + digits;
        }
        tokens.push({ type: 'NUMBER', value: Number(numStr) });
        continue;
      }

      // 双字符比较运算符
      const two = expr.slice(i, i + 2);
      if (two === '<=' || two === '>=' || two === '<>' || two === '!=' || two === '==') {
        tokens.push({ type: 'OP', value: two });
        i += 2;
        continue;
      }

      // 单字符运算符与分隔符
      if ('+-*/^%&=<>,:()'.includes(ch)) {
        if (ch === '(') tokens.push({ type: 'LPAREN', value: ch });
        else if (ch === ')') tokens.push({ type: 'RPAREN', value: ch });
        else if (ch === ',') tokens.push({ type: 'COMMA', value: ch });
        else if (ch === ':') tokens.push({ type: 'COLON', value: ch });
        else tokens.push({ type: 'OP', value: ch });
        i++;
        continue;
      }

      // 标识符 / 单元格引用 / 函数名（允许 $、字母、数字、下划线、点）
      if (/[A-Za-z_$]/.test(ch)) {
        let id = '';
        while (i < len && /[A-Za-z0-9_$.]/.test(expr[i])) id += expr[i++];
        tokens.push({ type: 'IDENT', value: id });
        continue;
      }

      throw new FormulaError('#ERROR!');
    }

    tokens.push({ type: 'EOF', value: '' });
    return tokens;
  }

  // ==================== 3. 递归下降语法分析与求值器 ====================

  const DIRECTION_KEYWORDS = new Set(['LEFT', 'RIGHT', 'ABOVE', 'UP', 'BELOW', 'DOWN', 'ROW', 'COL']);

  function evaluateFormula(formulaText, context) {
    const trimmed = String(formulaText || '').trim();
    if (!trimmed.startsWith('=')) return trimmed;
    const body = trimmed.slice(1).trim();
    if (!body) return '';

    const tokens = tokenize(body);
    let pos = 0;

    function peek(offset = 0) {
      return tokens[Math.min(pos + offset, tokens.length - 1)];
    }

    function consume() {
      return tokens[pos++];
    }

    function expect(type) {
      const t = peek();
      if (t.type !== type) throw new FormulaError('#ERROR!');
      return consume();
    }

    function toScalar(v) {
      if (v && v.__isRange) {
        return v.values.length > 0 ? v.values[0] : '';
      }
      return v;
    }

    function toNumber(v) {
      const s = toScalar(v);
      if (isFormulaError(s)) throw new FormulaError(s);
      if (s === '' || s === null || s === undefined) return 0;
      const n = parseStrictNumber(s);
      if (n === null) throw new FormulaError('#VALUE!');
      return n;
    }

    function toBool(v) {
      const s = toScalar(v);
      if (isFormulaError(s)) throw new FormulaError(s);
      if (typeof s === 'boolean') return s;
      if (typeof s === 'number') return s !== 0;
      const str = String(s || '').trim().toUpperCase();
      if (!str || str === 'FALSE' || str === '0') return false;
      if (str === 'TRUE') return true;
      const n = parseStrictNumber(str);
      return n !== null ? n !== 0 : true;
    }

    function collectNumbers(args) {
      const nums = [];
      for (const a of args) {
        if (a && a.__isRange) {
          for (const cellVal of a.values) {
            if (isFormulaError(cellVal)) throw new FormulaError(cellVal);
            const n = parseStrictNumber(cellVal);
            if (n !== null) nums.push(n);
          }
        } else {
          if (isFormulaError(a)) throw new FormulaError(a);
          if (typeof a === 'number' && Number.isFinite(a)) {
            nums.push(a);
          } else if (typeof a === 'boolean') {
            nums.push(a ? 1 : 0);
          } else {
            const n = parseStrictNumber(a);
            if (n !== null) nums.push(n);
          }
        }
      }
      return nums;
    }

    function collectRawValues(args) {
      const vals = [];
      for (const a of args) {
        if (a && a.__isRange) {
          for (const v of a.values) vals.push(v);
        } else {
          vals.push(a);
        }
      }
      return vals;
    }

    function makeCriteriaPredicate(criteriaRaw) {
      const c = toScalar(criteriaRaw);
      if (typeof c === 'number') {
        return (val) => {
          const n = parseStrictNumber(val);
          return n !== null && n === c;
        };
      }
      const str = String(c ?? '').trim();
      const opMatch = /^(<=|>=|<>|!=|=|<|>)(.*)$/.exec(str);
      if (opMatch) {
        const op = opMatch[1];
        const rhsStr = opMatch[2].trim();
        const rhsNum = parseStrictNumber(rhsStr);
        return (val) => {
          const lhsNum = parseStrictNumber(val);
          if (rhsNum !== null && lhsNum !== null) {
            if (op === '=') return lhsNum === rhsNum;
            if (op === '<>' || op === '!=') return lhsNum !== rhsNum;
            if (op === '<') return lhsNum < rhsNum;
            if (op === '<=') return lhsNum <= rhsNum;
            if (op === '>') return lhsNum > rhsNum;
            if (op === '>=') return lhsNum >= rhsNum;
          }
          const a = String(val ?? '').trim().toLowerCase();
          const b = rhsStr.toLowerCase();
          if (op === '=') return a === b;
          if (op === '<>' || op === '!=') return a !== b;
          if (op === '<') return a < b;
          if (op === '<=') return a <= b;
          if (op === '>') return a > b;
          if (op === '>=') return a >= b;
          return false;
        };
      }
      const numTarget = parseStrictNumber(str);
      return (val) => {
        if (numTarget !== null) {
          const n = parseStrictNumber(val);
          if (n !== null) return n === numTarget;
        }
        return String(val ?? '').trim().toLowerCase() === str.toLowerCase();
      };
    }

    function parseComparison() {
      let left = parseConcat();
      while (peek().type === 'OP' && ['=', '==', '!=', '<>', '<', '<=', '>', '>='].includes(peek().value)) {
        const op = consume().value;
        const right = parseConcat();
        const l = toScalar(left);
        const r = toScalar(right);
        if (isFormulaError(l)) throw new FormulaError(l);
        if (isFormulaError(r)) throw new FormulaError(r);
        const ln = parseStrictNumber(l);
        const rn = parseStrictNumber(r);
        const cmpL = (ln !== null && rn !== null) ? ln : String(l ?? '').toLowerCase();
        const cmpR = (ln !== null && rn !== null) ? rn : String(r ?? '').toLowerCase();
        if (op === '=' || op === '==') left = cmpL === cmpR;
        else if (op === '!=' || op === '<>') left = cmpL !== cmpR;
        else if (op === '<') left = cmpL < cmpR;
        else if (op === '<=') left = cmpL <= cmpR;
        else if (op === '>') left = cmpL > cmpR;
        else if (op === '>=') left = cmpL >= cmpR;
      }
      return left;
    }

    function parseConcat() {
      let left = parseAddSub();
      while (peek().type === 'OP' && peek().value === '&') {
        consume();
        const right = parseAddSub();
        const l = toScalar(left);
        const r = toScalar(right);
        if (isFormulaError(l)) throw new FormulaError(l);
        if (isFormulaError(r)) throw new FormulaError(r);
        left = formatResult(l) + formatResult(r);
      }
      return left;
    }

    function parseAddSub() {
      let left = parseMulDiv();
      while (peek().type === 'OP' && (peek().value === '+' || peek().value === '-')) {
        const op = consume().value;
        const right = parseMulDiv();
        const l = toNumber(left);
        const r = toNumber(right);
        left = op === '+' ? l + r : l - r;
      }
      return left;
    }

    function parseMulDiv() {
      let left = parsePower();
      while (peek().type === 'OP' && (peek().value === '*' || peek().value === '/')) {
        const op = consume().value;
        const right = parsePower();
        const l = toNumber(left);
        const r = toNumber(right);
        if (op === '*') left = l * r;
        else {
          if (r === 0) throw new FormulaError('#DIV/0!');
          left = l / r;
        }
      }
      return left;
    }

    function parsePower() {
      let base = parseUnary();
      if (peek().type === 'OP' && peek().value === '^') {
        consume();
        const exp = parsePower();
        base = Math.pow(toNumber(base), toNumber(exp));
      }
      return base;
    }

    function parseUnary() {
      if (peek().type === 'OP' && (peek().value === '+' || peek().value === '-')) {
        const op = consume().value;
        const val = toNumber(parseUnary());
        return op === '-' ? -val : val;
      }
      return parsePostfix();
    }

    function parsePostfix() {
      let val = parsePrimary();
      while (peek().type === 'OP' && peek().value === '%') {
        consume();
        val = toNumber(val) / 100;
      }
      return val;
    }

    function parseFunctionArgsRaw() {
      expect('LPAREN');
      const args = [];
      if (peek().type !== 'RPAREN') {
        while (true) {
          args.push(parseComparison());
          if (peek().type === 'COMMA') consume();
          else break;
        }
      }
      expect('RPAREN');
      return args;
    }

    function evalFunction(name, args) {
      switch (name) {
        case 'SUM':
          return collectNumbers(args).reduce((acc, x) => acc + x, 0);

        case 'AVG':
        case 'AVERAGE': {
          const nums = collectNumbers(args);
          if (nums.length === 0) throw new FormulaError('#DIV/0!');
          return nums.reduce((acc, x) => acc + x, 0) / nums.length;
        }

        case 'COUNT':
          return collectNumbers(args).length;

        case 'COUNTA':
          return collectRawValues(args).filter((v) => v !== null && v !== undefined && String(v).trim() !== '').length;

        case 'COUNTBLANK':
          return collectRawValues(args).filter((v) => v === null || v === undefined || String(v).trim() === '').length;

        case 'MIN': {
          const nums = collectNumbers(args);
          return nums.length === 0 ? 0 : Math.min(...nums);
        }

        case 'MAX': {
          const nums = collectNumbers(args);
          return nums.length === 0 ? 0 : Math.max(...nums);
        }

        case 'MEDIAN': {
          const nums = collectNumbers(args).sort((a, b) => a - b);
          if (nums.length === 0) return 0;
          const mid = Math.floor(nums.length / 2);
          return nums.length % 2 === 1 ? nums[mid] : (nums[mid - 1] + nums[mid]) / 2;
        }

        case 'PRODUCT': {
          const nums = collectNumbers(args);
          return nums.length === 0 ? 0 : nums.reduce((acc, x) => acc * x, 1);
        }

        case 'STDEV':
        case 'STDEV.S':
        case 'VAR':
        case 'VAR.S': {
          const nums = collectNumbers(args);
          if (nums.length < 2) throw new FormulaError('#DIV/0!');
          const mean = nums.reduce((a, b) => a + b, 0) / nums.length;
          const variance = nums.reduce((acc, x) => acc + Math.pow(x - mean, 2), 0) / (nums.length - 1);
          return name.startsWith('VAR') ? variance : Math.sqrt(variance);
        }

        case 'STDEVP':
        case 'STDEV.P':
        case 'VARP':
        case 'VAR.P': {
          const nums = collectNumbers(args);
          if (nums.length === 0) throw new FormulaError('#DIV/0!');
          const mean = nums.reduce((a, b) => a + b, 0) / nums.length;
          const variance = nums.reduce((acc, x) => acc + Math.pow(x - mean, 2), 0) / nums.length;
          return name.startsWith('VAR') ? variance : Math.sqrt(variance);
        }

        case 'COUNTIF': {
          if (args.length < 2) throw new FormulaError('#ERROR!');
          const rangeVals = collectRawValues([args[0]]);
          const pred = makeCriteriaPredicate(args[1]);
          return rangeVals.filter(pred).length;
        }

        case 'SUMIF': {
          if (args.length < 2) throw new FormulaError('#ERROR!');
          const rangeVals = collectRawValues([args[0]]);
          const pred = makeCriteriaPredicate(args[1]);
          const sumVals = args.length >= 3 ? collectRawValues([args[2]]) : rangeVals;
          let total = 0;
          for (let i = 0; i < rangeVals.length; i++) {
            if (pred(rangeVals[i])) {
              const n = parseStrictNumber(sumVals[i]);
              if (n !== null) total += n;
            }
          }
          return total;
        }

        case 'AVERAGEIF': {
          if (args.length < 2) throw new FormulaError('#ERROR!');
          const rangeVals = collectRawValues([args[0]]);
          const pred = makeCriteriaPredicate(args[1]);
          const avgVals = args.length >= 3 ? collectRawValues([args[2]]) : rangeVals;
          let total = 0;
          let cnt = 0;
          for (let i = 0; i < rangeVals.length; i++) {
            if (pred(rangeVals[i])) {
              const n = parseStrictNumber(avgVals[i]);
              if (n !== null) {
                total += n;
                cnt++;
              }
            }
          }
          if (cnt === 0) throw new FormulaError('#DIV/0!');
          return total / cnt;
        }

        case 'IF': {
          if (args.length < 2) throw new FormulaError('#ERROR!');
          return toBool(args[0]) ? toScalar(args[1]) : (args.length >= 3 ? toScalar(args[2]) : false);
        }

        case 'IFS': {
          if (args.length < 2 || args.length % 2 !== 0) throw new FormulaError('#ERROR!');
          for (let i = 0; i < args.length; i += 2) {
            if (toBool(args[i])) return toScalar(args[i + 1]);
          }
          throw new FormulaError('#N/A');
        }

        case 'AND': {
          const vals = collectRawValues(args);
          if (vals.length === 0) throw new FormulaError('#VALUE!');
          return vals.every((v) => toBool(v));
        }

        case 'OR': {
          const vals = collectRawValues(args);
          if (vals.length === 0) throw new FormulaError('#VALUE!');
          return vals.some((v) => toBool(v));
        }

        case 'NOT':
          if (args.length < 1) throw new FormulaError('#ERROR!');
          return !toBool(args[0]);

        case 'ABS':
          return Math.abs(toNumber(args[0]));

        case 'ROUND': {
          const x = toNumber(args[0]);
          const d = args.length >= 2 ? Math.trunc(toNumber(args[1])) : 0;
          const f = Math.pow(10, d);
          return Math.round((x + Number.EPSILON) * f) / f;
        }

        case 'ROUNDUP': {
          const x = toNumber(args[0]);
          const d = args.length >= 2 ? Math.trunc(toNumber(args[1])) : 0;
          const f = Math.pow(10, d);
          return (x >= 0 ? Math.ceil(x * f) : Math.floor(x * f)) / f;
        }

        case 'ROUNDDOWN':
        case 'TRUNC': {
          const x = toNumber(args[0]);
          const d = args.length >= 2 ? Math.trunc(toNumber(args[1])) : 0;
          const f = Math.pow(10, d);
          return Math.trunc(x * f) / f;
        }

        case 'FLOOR': {
          const x = toNumber(args[0]);
          const sig = args.length >= 2 ? toNumber(args[1]) : 1;
          if (sig === 0) throw new FormulaError('#DIV/0!');
          return Math.floor(x / sig) * sig;
        }

        case 'CEILING': {
          const x = toNumber(args[0]);
          const sig = args.length >= 2 ? toNumber(args[1]) : 1;
          if (sig === 0) throw new FormulaError('#DIV/0!');
          return Math.ceil(x / sig) * sig;
        }

        case 'INT':
          return Math.floor(toNumber(args[0]));

        case 'MOD': {
          const a = toNumber(args[0]);
          const b = toNumber(args[1]);
          if (b === 0) throw new FormulaError('#DIV/0!');
          return ((a % b) + b) % b;
        }

        case 'SQRT': {
          const x = toNumber(args[0]);
          if (x < 0) throw new FormulaError('#NUM!');
          return Math.sqrt(x);
        }

        case 'POWER':
        case 'POW':
          return Math.pow(toNumber(args[0]), toNumber(args[1]));

        case 'PI':
          return Math.PI;

        case 'SIGN':
          return Math.sign(toNumber(args[0]));

        case 'LN': {
          const x = toNumber(args[0]);
          if (x <= 0) throw new FormulaError('#NUM!');
          return Math.log(x);
        }

        case 'LOG': {
          const x = toNumber(args[0]);
          const base = args.length >= 2 ? toNumber(args[1]) : 10;
          if (x <= 0 || base <= 0 || base === 1) throw new FormulaError('#NUM!');
          return Math.log(x) / Math.log(base);
        }

        case 'EXP':
          return Math.exp(toNumber(args[0]));

        case 'LEN':
          return formatResult(toScalar(args[0])).length;

        case 'CONCAT':
        case 'CONCATENATE':
          return collectRawValues(args).map((v) => formatResult(v)).join('');

        case 'UPPER':
          return formatResult(toScalar(args[0])).toUpperCase();

        case 'LOWER':
          return formatResult(toScalar(args[0])).toLowerCase();

        case 'TRIM':
          return formatResult(toScalar(args[0])).trim();

        case 'LEFT': {
          const s = formatResult(toScalar(args[0]));
          const n = args.length >= 2 ? Math.max(0, Math.trunc(toNumber(args[1]))) : 1;
          return s.slice(0, n);
        }

        case 'RIGHT': {
          const s = formatResult(toScalar(args[0]));
          const n = args.length >= 2 ? Math.max(0, Math.trunc(toNumber(args[1]))) : 1;
          return n === 0 ? '' : s.slice(-n);
        }

        case 'MID': {
          const s = formatResult(toScalar(args[0]));
          const start = Math.max(1, Math.trunc(toNumber(args[1]))) - 1;
          const count = Math.max(0, Math.trunc(toNumber(args[2])));
          return s.slice(start, start + count);
        }

        default:
          throw new FormulaError('#NAME?');
      }
    }

    function parsePrimary() {
      const t = peek();

      if (t.type === 'NUMBER') {
        consume();
        return t.value;
      }

      if (t.type === 'STRING') {
        consume();
        return t.value;
      }

      if (t.type === 'LPAREN') {
        consume();
        const val = parseComparison();
        expect('RPAREN');
        return val;
      }

      if (t.type === 'IDENT') {
        consume();
        const upper = t.value.toUpperCase();

        // 函数调用：后紧跟 '('
        if (peek().type === 'LPAREN') {
          if (upper === 'IFERROR') {
            expect('LPAREN');
            let firstVal;
            let failed = false;
            try {
              firstVal = toScalar(parseComparison());
              if (isFormulaError(firstVal)) failed = true;
            } catch (err) {
              failed = true;
              // 跳到逗号
              let depth = 0;
              while (peek().type !== 'EOF') {
                if (peek().type === 'LPAREN') depth++;
                else if (peek().type === 'RPAREN') {
                  if (depth === 0) break;
                  depth--;
                } else if (peek().type === 'COMMA' && depth === 0) {
                  break;
                }
                consume();
              }
            }
            if (peek().type === 'COMMA') {
              consume();
              const fallback = parseComparison();
              expect('RPAREN');
              return failed ? toScalar(fallback) : firstVal;
            }
            expect('RPAREN');
            return failed ? '' : firstVal;
          }

          const args = parseFunctionArgsRaw();
          return evalFunction(upper, args);
        }

        // 布尔字面量
        if (upper === 'TRUE') return true;
        if (upper === 'FALSE') return false;

        // 方向关键字（LEFT / RIGHT / ABOVE / BELOW / ROW / COL）
        if (DIRECTION_KEYWORDS.has(upper)) {
          return { __isRange: true, values: context.getDirectionValues(upper) };
        }

        // 单元格引用或区域引用（如 B2 或 B2:G2）
        const ref1 = parseCellRef(t.value);
        if (ref1) {
          if (peek().type === 'COLON') {
            consume();
            const t2 = expect('IDENT');
            const ref2 = parseCellRef(t2.value);
            if (!ref2) throw new FormulaError('#REF!');
            return { __isRange: true, values: context.getRangeValues(ref1, ref2) };
          }
          return context.getCellValue(ref1.row, ref1.col);
        }

        throw new FormulaError('#NAME?');
      }

      throw new FormulaError('#ERROR!');
    }

    try {
      const result = toScalar(parseComparison());
      if (peek().type !== 'EOF') throw new FormulaError('#ERROR!');
      return formatResult(result);
    } catch (err) {
      if (err instanceof FormulaError) return err.code;
      return '#ERROR!';
    }
  }

  // ==================== 4. 表格公式状态管理与 ProseMirror 集成 ====================

  // Map<tableIndex, Map<"row:col", formulaString>>
  const tableFormulas = new Map();
  let activePageId = '';
  let activeLoadSeq = 0;
  let isRecalculating = false;
  let isFormulaInputFocused = false;
  let activeCellInfo = null; // { tableIdx, row, col, cellEl }
  let pendingRecalcTimer = null;

  const editorContentEl = document.getElementById('editor-content');
  const tableBarEl = document.getElementById('table-bar');
  const cellRefBadgeEl = document.getElementById('table-cell-ref');
  const fxBtnEl = document.getElementById('table-fx-btn');
  const formulaInputEl = document.getElementById('table-formula-input');
  const formulaPopoverEl = document.getElementById('formula-popover');

  function getProseMirrorView() {
    const pm = editorContentEl && editorContentEl.querySelector('.ProseMirror');
    if (pm && pm.editor && pm.editor.view) return pm.editor.view;
    return null;
  }

  function getTablesInDom() {
    const pm = editorContentEl && editorContentEl.querySelector('.ProseMirror');
    return pm ? Array.from(pm.querySelectorAll('table')) : [];
  }

  function getTableMatrix(tableEl) {
    const rows = Array.from(tableEl.rows || []);
    return rows.map((tr) => Array.from(tr.cells || []));
  }

  function getFormulaMap(tableIdx, createIfMissing) {
    let map = tableFormulas.get(tableIdx);
    if (!map && createIfMissing) {
      map = new Map();
      tableFormulas.set(tableIdx, map);
    }
    return map;
  }

  function getCellFormula(tableIdx, row, col) {
    const map = tableFormulas.get(tableIdx);
    return map ? (map.get(cellKey(row, col)) || '') : '';
  }

  function setCellFormulaInMap(tableIdx, row, col, formula) {
    const clean = String(formula || '').trim();
    if (!clean) {
      const map = tableFormulas.get(tableIdx);
      if (map) {
        map.delete(cellKey(row, col));
        if (map.size === 0) tableFormulas.delete(tableIdx);
      }
      return;
    }
    const normalized = clean.startsWith('=') ? clean : ('=' + clean);
    getFormulaMap(tableIdx, true).set(cellKey(row, col), normalized);
  }

  /** 保持表格公式状态与 UI 同步（不直接修改 ProseMirror 托管 td 属性，避免触发 DOMObserver 重绘） */
  function syncDomFormulaAttributes() {
    updateFormulaBarUi();
  }

  /** 定位当前光标所在单元格 */
  function locateActiveCell() {
    const sel = window.getSelection();
    let node = sel && sel.anchorNode ? sel.anchorNode : null;
    if (node && node.nodeType === 3) node = node.parentElement;
    if (!node || !node.closest) return null;
    const cellEl = node.closest('td, th');
    if (!cellEl) return null;
    const tableEl = cellEl.closest('table');
    if (!tableEl) return null;
    const tables = getTablesInDom();
    const tableIdx = tables.indexOf(tableEl);
    if (tableIdx < 0) return null;
    const matrix = getTableMatrix(tableEl);
    for (let r = 0; r < matrix.length; r++) {
      const c = matrix[r].indexOf(cellEl);
      if (c >= 0) {
        return { tableIdx, row: r, col: c, cellEl, tableEl };
      }
    }
    return null;
  }

  function updateFormulaBarUi() {
    if (!cellRefBadgeEl || !formulaInputEl) return;
    const info = locateActiveCell();
    if (info) {
      activeCellInfo = info;
    }
    if (!activeCellInfo) {
      cellRefBadgeEl.textContent = '--';
      if (!isFormulaInputFocused) formulaInputEl.value = '';
      return;
    }
    cellRefBadgeEl.textContent = cellAddress(activeCellInfo.row, activeCellInfo.col);
    if (!isFormulaInputFocused) {
      const f = getCellFormula(activeCellInfo.tableIdx, activeCellInfo.row, activeCellInfo.col);
      formulaInputEl.value = f || '';
    }
  }

  /** 计算单个表格的所有公式单元格，并通过单次 ProseMirror 事务更新变更的显示值 */
  function recalculateTable(tableIdx, options = {}) {
    const tables = getTablesInDom();
    const tableEl = tables[tableIdx];
    if (!tableEl) return false;
    const map = tableFormulas.get(tableIdx);
    if (!map || map.size === 0) {
      syncDomFormulaAttributes();
      return false;
    }

    const matrix = getTableMatrix(tableEl);
    const rowCount = matrix.length;
    const cache = new Map();
    const visiting = new Set();

    function getRawCellText(r, c) {
      if (r < 0 || r >= rowCount) return '';
      const rowCells = matrix[r];
      if (!rowCells || c < 0 || c >= rowCells.length) return '';
      return (rowCells[c].textContent || '').trim();
    }

    function evalCell(r, c) {
      if (r < 0 || r >= rowCount) return '';
      const rowCells = matrix[r];
      if (!rowCells || c < 0 || c >= rowCells.length) return '';
      const key = cellKey(r, c);
      if (cache.has(key)) return cache.get(key);

      const formula = map.get(key);
      if (!formula) {
        const text = getRawCellText(r, c);
        cache.set(key, text);
        return text;
      }

      if (visiting.has(key)) {
        return '#CYCLE!';
      }
      visiting.add(key);

      const ctx = {
        getCellValue(rr, cc) {
          return evalCell(rr, cc);
        },
        getRangeValues(ref1, ref2) {
          const rStart = Math.min(ref1.row, ref2.row);
          const rEnd = Math.max(ref1.row, ref2.row);
          const cStart = Math.min(ref1.col, ref2.col);
          const cEnd = Math.max(ref1.col, ref2.col);
          const vals = [];
          for (let rr = rStart; rr <= rEnd; rr++) {
            for (let cc = cStart; cc <= cEnd; cc++) {
              vals.push(evalCell(rr, cc));
            }
          }
          return vals;
        },
        getDirectionValues(dir) {
          const vals = [];
          const cols = matrix[r] ? matrix[r].length : 0;
          if (dir === 'LEFT') {
            for (let cc = 0; cc < c; cc++) vals.push(evalCell(r, cc));
          } else if (dir === 'RIGHT') {
            for (let cc = c + 1; cc < cols; cc++) vals.push(evalCell(r, cc));
          } else if (dir === 'ABOVE' || dir === 'UP') {
            for (let rr = 0; rr < r; rr++) vals.push(evalCell(rr, c));
          } else if (dir === 'BELOW' || dir === 'DOWN') {
            for (let rr = r + 1; rr < rowCount; rr++) vals.push(evalCell(rr, c));
          } else if (dir === 'ROW') {
            for (let cc = 0; cc < cols; cc++) {
              if (cc !== c) vals.push(evalCell(r, cc));
            }
          } else if (dir === 'COL') {
            for (let rr = 0; rr < rowCount; rr++) {
              if (rr !== r) vals.push(evalCell(rr, c));
            }
          }
          return vals;
        }
      };

      const evaluated = evaluateFormula(formula, ctx);
      visiting.delete(key);
      cache.set(key, evaluated);
      return evaluated;
    }

    const updates = []; // { cellEl, newText }
    for (const [key] of map.entries()) {
      const [rStr, cStr] = key.split(':');
      const r = parseInt(rStr, 10);
      const c = parseInt(cStr, 10);
      if (r < 0 || r >= rowCount || !matrix[r] || c < 0 || c >= matrix[r].length) {
        map.delete(key);
        continue;
      }
      const nextText = evalCell(r, c);
      const curText = getRawCellText(r, c);
      if (curText !== nextText) {
        updates.push({ cellEl: matrix[r][c], newText: nextText });
      }
    }

    let docUpdated = false;
    if (updates.length > 0) {
      const view = getProseMirrorView();
      if (view) {
        const { state } = view;
        let tr = state.tr;
        // 收集所有待替换的文档区间，按从后往前顺序替换避免位置偏移
        const replacements = [];
        for (const u of updates) {
          try {
            const domPos = view.posAtDOM(u.cellEl, 0);
            const $pos = state.doc.resolve(domPos);
            let cellDepth = -1;
            for (let d = $pos.depth; d >= 0; d--) {
              const typeName = $pos.node(d).type.name;
              if (typeName === 'tableCell' || typeName === 'tableHeader') {
                cellDepth = d;
                break;
              }
            }
            if (cellDepth < 0) continue;
            const cellStart = $pos.start(cellDepth);
            const cellNode = $pos.node(cellDepth);
            const firstChild = cellNode.firstChild;
            if (firstChild && firstChild.isTextblock) {
              const from = cellStart + 1;
              const to = cellStart + 1 + firstChild.content.size;
              replacements.push({ from, to, text: u.newText });
            }
          } catch (_) {
            // 忽略单个单元格定位失败
          }
        }

        replacements.sort((a, b) => b.from - a.from);
        for (const rep of replacements) {
          if (rep.text.length > 0) {
            tr = tr.insertText(rep.text, rep.from, rep.to);
          } else if (rep.to > rep.from) {
            tr = tr.delete(rep.from, rep.to);
          }
        }

        if (tr.docChanged) {
          if (!options.addToHistory) {
            tr.setMeta('addToHistory', false);
          }
          isRecalculating = true;
          try {
            view.dispatch(tr);
            docUpdated = true;
          } finally {
            isRecalculating = false;
          }
        }
      }
    }

    syncDomFormulaAttributes();
    return docUpdated;
  }

  function recalculateAllTables(options = {}) {
    const tables = getTablesInDom();
    let anyChanged = false;
    for (let i = 0; i < tables.length; i++) {
      if (recalculateTable(i, options)) anyChanged = true;
    }
    return anyChanged;
  }

  /**
   * 扫描单元格：
   * 1) 若某单元格原本有公式，但用户直接在格内改成了普通文本（不以 = 开头且不等于公式计算值），
   *    自动解除该格的公式绑定，防止旧公式把用户输入覆盖掉；
   * 2) 若需要提交当前格的 =公式，转为正式公式并求值。
   */
  function detectManualOverwriteAndRecalc() {
    if (isRecalculating) return;
    const tables = getTablesInDom();

    // 若光标正停留在某格且正在输入 =...，等待回车/Tab/离开后再提交
    const cur = locateActiveCell();
    for (let tIdx = 0; tIdx < tables.length; tIdx++) {
      const map = tableFormulas.get(tIdx);
      if (!map || map.size === 0) continue;
      if (cur && cur.tableIdx === tIdx) {
        const key = cellKey(cur.row, cur.col);
        if (map.has(key)) {
          const text = (cur.cellEl.textContent || '').trim();
          if (text.startsWith('=')) {
            // 用户正在重新输入公式，不覆盖
            continue;
          }
        }
      }
      recalculateTable(tIdx, { addToHistory: false });
    }
    syncDomFormulaAttributes();
    updateFormulaBarUi();
  }

  /** 尝试把指定单元格内以 "=" 开头的文本提交为动态公式 */
  function commitCellIfStartsWithEquals(cellInfo) {
    if (!cellInfo || !cellInfo.cellEl) return false;
    const text = (cellInfo.cellEl.textContent || '').trim();
    if (!text.startsWith('=')) return false;
    if (text.length <= 1) return false;

    setCellFormulaInMap(cellInfo.tableIdx, cellInfo.row, cellInfo.col, text);
    const changed = recalculateTable(cellInfo.tableIdx, { addToHistory: true });
    syncDomFormulaAttributes();
    updateFormulaBarUi();
    if (!changed) {
      notifyFormulaOnlyChanged();
    }
    return true;
  }

  /** 将公式应用到指定单元格（来自 fx 栏或函数模板） */
  function applyFormulaFromBar(rawFormula) {
    const info = activeCellInfo || locateActiveCell();
    if (!info) return;
    const trimmed = String(rawFormula || '').trim();
    if (!trimmed) {
      // 清空公式：仅移除 data-formula，保留当前文本
      setCellFormulaInMap(info.tableIdx, info.row, info.col, '');
      syncDomFormulaAttributes();
      updateFormulaBarUi();
      notifyFormulaOnlyChanged();
      return;
    }

    const formula = trimmed.startsWith('=') ? trimmed : ('=' + trimmed);
    setCellFormulaInMap(info.tableIdx, info.row, info.col, formula);
    const changed = recalculateTable(info.tableIdx, { addToHistory: true });
    activeCellInfo = info;
    if (cellRefBadgeEl) cellRefBadgeEl.textContent = cellAddress(info.row, info.col);
    if (formulaInputEl) formulaInputEl.value = formula;
    if (!changed) {
      notifyFormulaOnlyChanged(info);
    }
  }

  // ==================== 5. 增删行列时自动平移公式坐标与单元格引用 ====================

  function shiftFormulaRefs(formula, axis, atIndex, delta) {
    // 仅平移 A1 / $A$1 形式的引用，保留 LEFT/ABOVE 等方向关键字不动
    return formula.replace(/(\$?)([A-Za-z]{1,3})(\$?)(\d+)(?!\s*\()/g, (match, dCol, colStr, dRow, rowStr) => {
      let col = letterToColIndex(colStr);
      let row = parseInt(rowStr, 10) - 1;
      if (axis === 'row' && row >= atIndex) {
        row = Math.max(0, row + delta);
      } else if (axis === 'col' && col >= atIndex) {
        col = Math.max(0, col + delta);
      }
      return dCol + colIndexToLetter(col) + dRow + String(row + 1);
    });
  }

  function shiftTableFormulasOnStructureChange(tableIdx, act, curRow, curCol) {
    const map = tableFormulas.get(tableIdx);
    if (!map || map.size === 0) return;

    let axis = null;
    let atIndex = 0;
    let delta = 0;
    if (act === 'rowAbove') { axis = 'row'; atIndex = curRow; delta = 1; }
    else if (act === 'rowBelow') { axis = 'row'; atIndex = curRow + 1; delta = 1; }
    else if (act === 'delRow') { axis = 'row'; atIndex = curRow; delta = -1; }
    else if (act === 'colLeft') { axis = 'col'; atIndex = curCol; delta = 1; }
    else if (act === 'colRight') { axis = 'col'; atIndex = curCol + 1; delta = 1; }
    else if (act === 'delCol') { axis = 'col'; atIndex = curCol; delta = -1; }
    else if (act === 'delTable') {
      tableFormulas.delete(tableIdx);
      return;
    } else {
      return;
    }

    const nextMap = new Map();
    for (const [key, formula] of map.entries()) {
      const [rStr, cStr] = key.split(':');
      let r = parseInt(rStr, 10);
      let c = parseInt(cStr, 10);

      if (axis === 'row') {
        if (delta < 0 && r === atIndex) continue; // 被删行上的公式移除
        if (r >= atIndex) r += delta;
      } else if (axis === 'col') {
        if (delta < 0 && c === atIndex) continue; // 被删列上的公式移除
        if (c >= atIndex) c += delta;
      }

      if (r >= 0 && c >= 0) {
        nextMap.set(cellKey(r, c), shiftFormulaRefs(formula, axis, atIndex, delta));
      }
    }

    if (nextMap.size > 0) tableFormulas.set(tableIdx, nextMap);
    else tableFormulas.delete(tableIdx);
  }

  // ==================== 6. HTML 持久化：加载提取 & 保存注入 data-formula ====================

  function extractFormulasFromHtml(html) {
    tableFormulas.clear();
    if (!html || typeof html !== 'string' || !html.includes('data-formula')) {
      return;
    }
    try {
      const doc = new DOMParser().parseFromString(html, 'text/html');
      const tables = Array.from(doc.querySelectorAll('table'));
      tables.forEach((tbl, tIdx) => {
        const rows = Array.from(tbl.rows || []);
        rows.forEach((tr, rIdx) => {
          const cells = Array.from(tr.cells || []);
          cells.forEach((cell, cIdx) => {
            const f = cell.getAttribute('data-formula');
            if (f && f.trim()) {
              setCellFormulaInMap(tIdx, rIdx, cIdx, f);
            }
          });
        });
      });
    } catch (_) {
      // ignore parse errors
    }
  }

  function injectFormulasIntoHtml(html) {
    if (!html || typeof html !== 'string' || tableFormulas.size === 0) {
      return html;
    }
    try {
      const doc = new DOMParser().parseFromString('<body>' + html + '</body>', 'text/html');
      const tables = Array.from(doc.body.querySelectorAll('table'));
      let injected = false;
      tables.forEach((tbl, tIdx) => {
        const map = tableFormulas.get(tIdx);
        if (!map || map.size === 0) return;
        const rows = Array.from(tbl.rows || []);
        rows.forEach((tr, rIdx) => {
          const cells = Array.from(tr.cells || []);
          cells.forEach((cell, cIdx) => {
            const f = map.get(cellKey(rIdx, cIdx));
            if (f) {
              cell.setAttribute('data-formula', f);
              injected = true;
            }
          });
        });
      });
      return injected ? doc.body.innerHTML : html;
    } catch (_) {
      return html;
    }
  }

  // ==================== 7. 拦截 C# 桥接（loadPage / flushAndGet / postMessage） ====================

  let originalPostMessage = null;
  if (window.chrome && window.chrome.webview && typeof window.chrome.webview.postMessage === 'function') {
    originalPostMessage = window.chrome.webview.postMessage.bind(window.chrome.webview);
    window.chrome.webview.postMessage = function (payload) {
      if (payload && payload.type === 'contentChanged' && typeof payload.html === 'string') {
        payload = Object.assign({}, payload, { html: injectFormulasIntoHtml(payload.html) });
      }
      return originalPostMessage(payload);
    };
  }

  function notifyFormulaOnlyChanged(info) {
    // 优先通过 ProseMirror 对当前单元格做一次无感知原位重写，让 TipTap 原生 onUpdate() 生成纯净 HTML 并触发防抖落盘
    const target = info || activeCellInfo || locateActiveCell();
    const view = getProseMirrorView();
    if (target && target.cellEl && view) {
      try {
        const { state } = view;
        const domPos = view.posAtDOM(target.cellEl, 0);
        const $pos = state.doc.resolve(domPos);
        let cellDepth = -1;
        for (let d = $pos.depth; d >= 0; d--) {
          const typeName = $pos.node(d).type.name;
          if (typeName === 'tableCell' || typeName === 'tableHeader') {
            cellDepth = d;
            break;
          }
        }
        if (cellDepth >= 0) {
          const cellStart = $pos.start(cellDepth);
          const firstChild = $pos.node(cellDepth).firstChild;
          if (firstChild && firstChild.isTextblock) {
            const from = cellStart + 1;
            const to = cellStart + 1 + firstChild.content.size;
            const text = firstChild.textContent || '';
            let tr = state.tr;
            if (text.length > 0) {
              tr = tr.insertText(text, from, to);
            } else {
              tr = tr.insertText(' ', from, to).delete(from, from + 1);
            }
            tr.setMeta('addToHistory', false);
            isRecalculating = true;
            try {
              view.dispatch(tr);
              return;
            } finally {
              isRecalculating = false;
            }
          }
        }
      } catch (_) {
        // ignore
      }
    }
  }

  if (window.sinNoteApi) {
    const origLoadPage = window.sinNoteApi.loadPage;
    if (typeof origLoadPage === 'function') {
      window.sinNoteApi.loadPage = function (payload) {
        if (payload) {
          activePageId = payload.pageId || '';
          activeLoadSeq = Number(payload.loadSeq) || 0;
          extractFormulasFromHtml(payload.html || '');
        }
        const res = origLoadPage.apply(this, arguments);
        // setContent 是同步的：立即同步 DOM 标记，再在下一帧兜底重算
        syncDomFormulaAttributes();
        updateFormulaBarUi();
        requestAnimationFrame(() => {
          syncDomFormulaAttributes();
          recalculateAllTables({ addToHistory: false });
          updateFormulaBarUi();
        });
        return res;
      };
    }

    const origFlushAndGet = window.sinNoteApi.flushAndGet;
    if (typeof origFlushAndGet === 'function') {
      window.sinNoteApi.flushAndGet = function () {
        const res = origFlushAndGet.apply(this, arguments);
        if (res && typeof res.html === 'string') {
          res.html = injectFormulasIntoHtml(res.html);
        }
        return res;
      };
    }
  }

  // ==================== 8. 事件监听：实时重算、回车提交、fx 公式栏与函数速查浮层 ====================

  // 监听表格内输入与按键
  if (editorContentEl) {
    // 1) 回车 / Tab 直接提交当前格的 "=公式"
    editorContentEl.addEventListener('keydown', (e) => {
      if (e.key === 'Enter' && !e.shiftKey && !e.ctrlKey && !e.altKey) {
        const info = locateActiveCell();
        if (info && (info.cellEl.textContent || '').trim().startsWith('=')) {
          e.preventDefault();
          e.stopPropagation();
          commitCellIfStartsWithEquals(info);
          return;
        }
      }
      if (e.key === 'Tab') {
        const info = locateActiveCell();
        if (info && (info.cellEl.textContent || '').trim().startsWith('=')) {
          // 允许 Tab 正常切格，但先提交当前格公式
          commitCellIfStartsWithEquals(info);
        }
      }
      // 2) 在公式格中直接按键覆写普通内容（非快捷键、非方向键）时，允许用户清除公式
      if (e.key.length === 1 && !e.ctrlKey && !e.altKey && !e.metaKey) {
        const info = locateActiveCell();
        if (info && getCellFormula(info.tableIdx, info.row, info.col)) {
          const curText = (info.cellEl.textContent || '').trim();
          if (e.key !== '=' && curText.length > 0) {
            // 若用户不是按 = 重新写公式，则解除旧公式绑定，让用户自由改为普通文字/数字
            setCellFormulaInMap(info.tableIdx, info.row, info.col, '');
            syncDomFormulaAttributes();
          }
        }
      }
      if (e.key === 'Backspace' || e.key === 'Delete') {
        const info = locateActiveCell();
        if (info && getCellFormula(info.tableIdx, info.row, info.col)) {
          setCellFormulaInMap(info.tableIdx, info.row, info.col, '');
          syncDomFormulaAttributes();
          setTimeout(updateFormulaBarUi, 10);
        }
      }
    }, true);

    // 3) 单元格失焦/切换时自动提交 "=公式" 并刷新 fx 栏
    let prevCellInfo = null;
    document.addEventListener('selectionchange', () => {
      const next = locateActiveCell();
      if (prevCellInfo && (!next || next.cellEl !== prevCellInfo.cellEl)) {
        if (document.contains(prevCellInfo.cellEl)) {
          commitCellIfStartsWithEquals(prevCellInfo);
        }
      }
      prevCellInfo = next;
      updateFormulaBarUi();
    });

    // 4) 内容变动时防抖重算所有公式（同时监听 TipTap update 事件与 MutationObserver，支持打字、粘贴、撤销/重做）
    function scheduleRecalc() {
      if (isRecalculating) return;
      if (pendingRecalcTimer) clearTimeout(pendingRecalcTimer);
      pendingRecalcTimer = setTimeout(() => {
        pendingRecalcTimer = null;
        detectManualOverwriteAndRecalc();
      }, 50);
    }

    const pmElForHook = editorContentEl.querySelector('.ProseMirror');
    if (pmElForHook && pmElForHook.editor && typeof pmElForHook.editor.on === 'function') {
      pmElForHook.editor.on('update', scheduleRecalc);
      pmElForHook.editor.on('selectionUpdate', updateFormulaBarUi);
    }

    const observer = new MutationObserver(scheduleRecalc);
    observer.observe(editorContentEl, {
      subtree: true,
      characterData: true,
      childList: true
    });
  }

  // 监听表格工具栏增删行列按钮（capture 阶段先记录光标位置并平移公式坐标）
  if (tableBarEl) {
    tableBarEl.addEventListener('click', (e) => {
      const btn = e.target && e.target.closest ? e.target.closest('button[data-act]') : null;
      if (!btn) return;
      const act = btn.getAttribute('data-act');
      const info = locateActiveCell() || activeCellInfo;
      if (!info) return;
      shiftTableFormulasOnStructureChange(info.tableIdx, act, info.row, info.col);
      setTimeout(() => {
        syncDomFormulaAttributes();
        recalculateAllTables({ addToHistory: false });
        updateFormulaBarUi();
      }, 30);
    }, true);
  }

  // fx 公式栏交互
  if (formulaInputEl) {
    let formulaInputDirty = false;
    let formulaInputCancelled = false;

    formulaInputEl.addEventListener('focus', () => {
      isFormulaInputFocused = true;
      formulaInputDirty = false;
      formulaInputCancelled = false;
    });
    formulaInputEl.addEventListener('input', () => {
      formulaInputDirty = true;
    });
    formulaInputEl.addEventListener('blur', () => {
      isFormulaInputFocused = false;
      if (formulaInputDirty && !formulaInputCancelled) {
        formulaInputDirty = false;
        applyFormulaFromBar(formulaInputEl.value);
      }
      formulaInputCancelled = false;
    });
    formulaInputEl.addEventListener('keydown', (e) => {
      e.stopPropagation();
      if (e.key === 'Enter') {
        e.preventDefault();
        formulaInputDirty = false;
        applyFormulaFromBar(formulaInputEl.value);
        isFormulaInputFocused = false;
        formulaInputEl.blur();
        if (window.sinNoteApi && typeof window.sinNoteApi.focusEditor === 'function') {
          window.sinNoteApi.focusEditor();
        }
      } else if (e.key === 'Escape') {
        e.preventDefault();
        formulaInputDirty = false;
        formulaInputCancelled = true;
        isFormulaInputFocused = false;
        updateFormulaBarUi();
        formulaInputEl.blur();
        if (window.sinNoteApi && typeof window.sinNoteApi.focusEditor === 'function') {
          window.sinNoteApi.focusEditor();
        }
      }
    });
  }

  // fx 函数速查浮层
  const FORMULA_PRESETS = [
    { label: '左侧求和', formula: '=SUM(LEFT)', desc: '统计当前格左侧所有数字之和（自动忽略文本）' },
    { label: '上方求和', formula: '=SUM(ABOVE)', desc: '统计当前格上方所有数字之和' },
    { label: '左侧平均', formula: '=AVERAGE(LEFT)', desc: '计算左侧数字的平均值' },
    { label: '上方平均', formula: '=AVERAGE(ABOVE)', desc: '计算上方数字的平均值' },
    { label: '左侧计数', formula: '=COUNT(LEFT)', desc: '统计左侧数字单元格个数' },
    { label: '左侧最大', formula: '=MAX(LEFT)', desc: '取左侧最大数值' },
    { label: '左侧最小', formula: '=MIN(LEFT)', desc: '取左侧最小数值' },
    { label: '区域求和', formula: '=SUM(B2:G2)', desc: '按 Excel 坐标范围求和（如 B2:G2）' },
    { label: '差值计算', formula: '=33-SUM(LEFT)', desc: '目标值减去左侧总和（算剩余数量）' },
    { label: '保留两位小数', formula: '=ROUND(AVERAGE(LEFT), 2)', desc: '平均值四舍五入保留 2 位小数' },
    { label: '条件判断', formula: '=IF(SUM(LEFT)>=33, "完成", "未完")', desc: '满足条件返回指定文本或数值' },
    { label: '条件求和', formula: '=SUMIF(LEFT, ">5")', desc: '仅统计左侧大于 5 的数字之和' }
  ];

  function closeFormulaPopover() {
    if (formulaPopoverEl) formulaPopoverEl.hidden = true;
  }

  function openFormulaPopover() {
    if (!formulaPopoverEl || !fxBtnEl) return;
    if (!formulaPopoverEl.hidden) {
      formulaPopoverEl.hidden = true;
      return;
    }

    const listEl = formulaPopoverEl.querySelector('#formula-preset-list');
    if (listEl && listEl.childElementCount === 0) {
      FORMULA_PRESETS.forEach((item) => {
        const btn = document.createElement('button');
        btn.type = 'button';
        btn.className = 'sinnote-fx-item';
        btn.innerHTML =
          '<span class="sinnote-fx-item-top">' +
          '<span class="sinnote-fx-item-name">' + item.label + '</span>' +
          '<code>' + item.formula + '</code>' +
          '</span>' +
          '<span class="sinnote-fx-item-desc">' + item.desc + '</span>';
        btn.addEventListener('click', () => {
          closeFormulaPopover();
          if (formulaInputEl) {
            formulaInputEl.value = item.formula;
            applyFormulaFromBar(item.formula);
          }
        });
        listEl.appendChild(btn);
      });
    }

    const rect = fxBtnEl.getBoundingClientRect();
    formulaPopoverEl.style.left = Math.max(12, Math.min(rect.left, window.innerWidth - 360)) + 'px';
    formulaPopoverEl.style.top = (rect.bottom + 6) + 'px';
    formulaPopoverEl.hidden = false;
  }

  if (fxBtnEl) {
    fxBtnEl.addEventListener('click', (e) => {
      e.preventDefault();
      e.stopPropagation();
      openFormulaPopover();
    });
  }

  document.addEventListener('mousedown', (e) => {
    if (formulaPopoverEl && !formulaPopoverEl.hidden) {
      if (!formulaPopoverEl.contains(e.target) && e.target !== fxBtnEl) {
        closeFormulaPopover();
      }
    }
  });

  document.addEventListener('keydown', (e) => {
    if (e.key === 'Escape' && formulaPopoverEl && !formulaPopoverEl.hidden) {
      closeFormulaPopover();
    }
  });

  // 暴露给调试/测试使用
  window.sinNoteFormula = {
    evaluateFormula,
    recalculateAllTables,
    applyFormulaFromBar
  };
})();
