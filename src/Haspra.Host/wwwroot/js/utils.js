const SVG_NS = 'http://www.w3.org/2000/svg';

export function el(tag, attrs, children) {
  const node = document.createElement(tag);
  if (attrs) {
    for (const [k, v] of Object.entries(attrs)) {
      if (v === null || v === undefined || v === false) continue;
      if (k === 'className') node.className = v;
      else if (k === 'textContent') node.textContent = String(v);
      else if (k === 'hidden') node.hidden = Boolean(v);
      else if (k === 'disabled') node.disabled = Boolean(v);
      else if (k === 'checked') node.checked = Boolean(v);
      else if (k === 'selected') node.selected = Boolean(v);
      else if (k.startsWith('on') && typeof v === 'function') {
        node.addEventListener(k.slice(2).toLowerCase(), v);
      } else {
        node.setAttribute(k, String(v));
      }
    }
  }
  if (children !== undefined && children !== null) {
    const list = Array.isArray(children) ? children : [children];
    for (const c of list) {
      if (c === null || c === undefined || c === false) continue;
      node.appendChild(typeof c === 'string' || typeof c === 'number' ? document.createTextNode(String(c)) : c);
    }
  }
  return node;
}

function svgEl(tag, attrs) {
  const node = document.createElementNS(SVG_NS, tag);
  if (attrs) {
    for (const [k, v] of Object.entries(attrs)) {
      node.setAttribute(k, String(v));
    }
  }
  return node;
}

export function svgIcon(name, size) {
  const s = size || 14;
  const svg = svgEl('svg', {
    width: s,
    height: s,
    viewBox: '0 0 24 24',
    fill: 'none',
    stroke: 'currentColor',
    'stroke-width': '1.9',
    'stroke-linecap': 'round',
    'stroke-linejoin': 'round',
    'aria-hidden': 'true'
  });
  if (name === 'hasp') {
    svg.appendChild(svgEl('rect', { x: '2', y: '5.5', width: '5.5', height: '13', rx: '1.5' }));
    svg.appendChild(svgEl('circle', { cx: '4.75', cy: '9.25', r: '0.9', fill: 'currentColor', stroke: 'none' }));
    svg.appendChild(svgEl('circle', { cx: '4.75', cy: '14.75', r: '0.9', fill: 'currentColor', stroke: 'none' }));
    svg.appendChild(svgEl('path', { d: 'M7.5 8.5h10a3.5 3.5 0 0 1 0 7h-10' }));
    svg.appendChild(svgEl('path', { d: 'M16.5 5.5v3M16.5 15.5v3' }));
    svg.appendChild(svgEl('circle', { cx: '16.5', cy: '12', r: '1.65' }));
  } else if (name === 'stop') {
    svg.appendChild(svgEl('rect', { x: '5', y: '5', width: '14', height: '14', rx: '2' }));
  } else if (name === 'shield') {
    svg.appendChild(svgEl('path', { d: 'M12 22s8-4 8-10V5l-8-3-8 3v7c0 6 8 10 8 10z' }));
  } else if (name === 'copy') {
    svg.appendChild(svgEl('rect', { x: '9', y: '9', width: '13', height: '13', rx: '2' }));
    svg.appendChild(svgEl('path', { d: 'M5 15H4a2 2 0 0 1-2-2V4a2 2 0 0 1 2-2h9a2 2 0 0 1 2 2v1' }));
  } else if (name === 'terminal') {
    svg.appendChild(svgEl('polyline', { points: '4 17 10 11 4 5' }));
    svg.appendChild(svgEl('line', { x1: '12', y1: '19', x2: '20', y2: '19' }));
  }
  return svg;
}

export function formatTimeShort(iso) {
  if (!iso) return '-';
  const d = new Date(iso);
  if (Number.isNaN(d.getTime())) return '-';
  const pad = (n) => String(n).padStart(2, '0');
  return pad(d.getHours()) + ':' + pad(d.getMinutes()) + ':' + pad(d.getSeconds()) + '.' + String(d.getMilliseconds()).padStart(3, '0');
}

export function formatDateTime(iso) {
  if (!iso) return 'Never';
  const d = new Date(iso);
  if (Number.isNaN(d.getTime())) return 'Never';
  return d.toISOString().replace('T', ' ').slice(0, 19) + ' UTC';
}

export function formatCountdown(ms) {
  const clamped = Math.max(0, Math.ceil(ms / 1000));
  const m = Math.floor(clamped / 60);
  const s = clamped % 60;
  return String(m).padStart(2, '0') + ':' + String(s).padStart(2, '0');
}

export function formatElapsed(ms) {
  const sec = Math.max(0, ms / 1000);
  const m = Math.floor(sec / 60);
  const rem = (sec % 60).toFixed(1).padStart(4, '0');
  return String(m).padStart(2, '0') + ':' + rem;
}

export function formatHeartbeatText(iso) {
  if (!iso) return 'Heartbeat sent (10s)';
  const d = new Date(iso);
  if (Number.isNaN(d.getTime())) return 'Heartbeat sent (10s)';
  const pad = (n) => String(n).padStart(2, '0');
  return 'Heartbeat OK (' + pad(d.getUTCHours()) + ':' + pad(d.getUTCMinutes()) + ':' + pad(d.getUTCSeconds()) + ')';
}

export function isValidAlias(alias) {
  return /^[a-z0-9][a-z0-9-]{1,31}$/.test(alias || '');
}

export function validateRootPath(raw) {
  const p = (raw || '').trim();
  if (!p) return 'Root path is required.';
  if (p.startsWith('\\\\?\\') || p.startsWith('\\\\.\\')) return 'Extended device prefixes are forbidden.';
  if (p.startsWith('\\\\')) return 'UNC network paths are forbidden.';
  if (/^[A-Za-z]:\\?$/.test(p) || p === '/') return 'Raw drive or filesystem root cannot be registered.';
  if (p.includes('..')) return 'Parent traversal segments are forbidden.';
  const afterDrive = /^[A-Za-z]:/.test(p) ? p.slice(2) : p;
  if (afterDrive.includes(':')) return 'Alternate data streams or colons in path segments are forbidden.';
  const lower = p.toLowerCase();
  const forbidden = ['c:\\windows', '/etc', '/proc', '/sys', '/dev', '.ssh', '.gnupg', '.aws'];
  if (forbidden.some((f) => lower === f || lower.startsWith(f + '\\') || lower.startsWith(f + '/'))) {
    return 'Protected system or credential directories cannot be registered.';
  }
  if (!/^[A-Za-z]:\\/.test(p) && !p.startsWith('/')) {
    return 'Root path must be an absolute local directory path.';
  }
  return null;
}

export function canApproveForSession(item) {
  return Boolean(
    item &&
    item.tool !== 'oauth_authorize' &&
    Array.isArray(item.sessionScopeOptions) &&
    item.sessionScopeOptions.length > 0
  );
}

export function formatDiffLineText(line) {
  if (!line) return '';
  const text = line.text != null ? String(line.text) : '';
  if (line.type === 'hunk') return text;
  if (line.type === 'add') return '+ ' + text;
  if (line.type === 'del') return '- ' + text;
  return '  ' + text;
}

export function getOAuthStatus(tokenStatus) {
  if (!tokenStatus) return null;
  return tokenStatus.oAuth || tokenStatus.oauth || null;
}

export function getOAuthPayload(item) {
  if (!item) return null;
  return item.oAuthPayload || item.oauthPayload || null;
}

export function buildApprovalNotificationBody(item) {
  if (!item) return 'Approval required';
  const workspace = item.workspace || 'workspace';
  if (item.tool === 'apply_edits') {
    const ep = item.editPayload || {};
    const dominantOp = ep.dominantOp || 'EDIT';
    const fileCount = Array.isArray(ep.files) ? ep.files.length : 0;
    return workspace + ' \u00B7 ' + dominantOp + ' (' + fileCount + ' file(s))';
  }
  if (item.tool === 'run_checks') {
    const cp = item.checkPayload || {};
    const target = cp.preset ? ('preset:' + cp.preset) : (cp.executable || 'command');
    return workspace + ' \u00B7 ' + target;
  }
  if (item.tool === 'oauth_authorize') {
    const oauthPayload = getOAuthPayload(item) || {};
    return 'OAuth 2.1 Connect \u00B7 ' + (oauthPayload.redirectHost || 'external client');
  }
  return workspace + ' \u00B7 Approval required';
}

export function createToast(dom) {
  return function toast(message, tone) {
    const badgeClass = tone === 'error' ? 'badge-rose' : tone === 'warn' ? 'badge-amber' : 'badge-teal';
    const label = tone === 'error' ? 'ERROR' : tone === 'warn' ? 'NOTICE' : 'OK';
    const item = el('div', { className: 'toast-item' }, [
      el('span', { className: 'badge ' + badgeClass, textContent: label }),
      el('span', { textContent: message })
    ]);
    dom.toastStack.appendChild(item);
    setTimeout(() => item.remove(), 4000);
  };
}

export function createCopyText(toast) {
  return async function copyText(text, sourceInput) {
    try {
      if (navigator.clipboard && typeof navigator.clipboard.writeText === 'function') {
        await navigator.clipboard.writeText(text);
        toast('Copied to clipboard', 'ok');
        return;
      }
    } catch (_) {
      /* fall through to manual highlight notice */
    }
    if (sourceInput && typeof sourceInput.select === 'function') {
      sourceInput.focus();
      sourceInput.select();
    }
    toast('Clipboard unavailable \u2014 text highlighted, press Ctrl+C', 'warn');
  };
}

export function initTheme(dom) {
  function applyTheme(theme) {
    const next = theme === 'light' ? 'light' : 'dark';
    document.documentElement.setAttribute('data-theme', next);
    dom.iconSun.toggleAttribute('hidden', next !== 'dark');
    dom.iconMoon.toggleAttribute('hidden', next !== 'light');
    try { localStorage.setItem('haspra_theme', next); } catch (_) { /* ignore */ }
  }

  let initialTheme = 'dark';
  try { initialTheme = localStorage.getItem('haspra_theme') || 'dark'; } catch (_) { /* ignore */ }
  applyTheme(initialTheme);

  dom.btnTheme.addEventListener('click', () => {
    const cur = document.documentElement.getAttribute('data-theme');
    applyTheme(cur === 'dark' ? 'light' : 'dark');
  });
}
