/* Live Transport Client (Local Admin API :5101) */
export class LiveHaspraClient {
  constructor(csrfToken, options) {
    this.csrfToken = csrfToken || '';
    this.onCsrfInvalid = options && typeof options.onCsrfInvalid === 'function' ? options.onCsrfInvalid : null;
    this.eventSource = null;
  }

  async _req(method, url, body) {
    const headers = { 'X-Haspra-Csrf': this.csrfToken };
    const opts = { method, headers, credentials: 'same-origin' };
    if (body !== undefined) {
      headers['Content-Type'] = 'application/json';
      opts.body = JSON.stringify(body);
    }
    const res = await fetch(url, opts);
    if (!res.ok) {
      let err = { errorCode: 'HTTP_' + res.status, message: 'Request failed with status ' + res.status };
      try {
        const parsed = await res.json();
        if (parsed && (parsed.message || parsed.errorCode)) {
          err = {
            errorCode: parsed.errorCode || err.errorCode,
            message: parsed.message || err.message,
            validationErrors: parsed.validationErrors
          };
        }
      } catch (_) { /* keep generic */ }
      if (err.errorCode === 'CSRF_INVALID' && this.onCsrfInvalid) {
        this.onCsrfInvalid(err.message);
      }
      const e = new Error(err.message);
      e.errorCode = err.errorCode;
      e.validationErrors = err.validationErrors;
      throw e;
    }
    const ct = res.headers.get('content-type') || '';
    return ct.includes('application/json') ? res.json() : res.text();
  }

  getState() { return this._req('GET', '/admin/api/state'); }

  subscribe(onEvent) {
    if (this.eventSource) this.eventSource.close();
    const es = new EventSource('/admin/api/stream');
    const events = [
      'snapshot', 'pending_approval', 'approval_heartbeat', 'approval_resolved',
      'process_state', 'audit_entry', 'mode_changed', 'session_rules_updated',
      'workspaces_updated', 'token_status_changed', 'host_updated'
    ];
    for (const type of events) {
      es.addEventListener(type, (ev) => {
        try {
          onEvent(type, JSON.parse(ev.data));
        } catch (_) { /* ignore malformed frame */ }
      });
    }
    es.onerror = () => {
      const closedState = typeof EventSource !== 'undefined' && typeof EventSource.CLOSED === 'number'
        ? EventSource.CLOSED
        : 2;
      if (es.readyState === closedState) {
        onEvent('_stream_closed', { connected: false, closed: true });
      } else {
        onEvent('_stream_error', { connected: false, closed: false });
      }
    };
    es.onopen = () => onEvent('_stream_open', { connected: true });
    this.eventSource = es;
    return () => {
      es.close();
      if (this.eventSource === es) this.eventSource = null;
    };
  }

  resolveApproval(id, payload) { return this._req('POST', '/admin/api/approvals/' + encodeURIComponent(id) + '/resolve', payload); }
  deleteSessionRule(id) { return this._req('DELETE', '/admin/api/session-rules/' + encodeURIComponent(id)); }
  resetSessionRules() { return this._req('DELETE', '/admin/api/session-rules'); }
  setAutoApprove({ mode }) { return this._req('POST', '/admin/api/controls/auto-approve', { mode }); }
  setPaused(paused) { return this._req('POST', '/admin/api/controls/pause', { paused: Boolean(paused) }); }
  dismissLoopBreaker() { return this._req('POST', '/admin/api/controls/loop-breaker/dismiss', {}); }
  killProcess(pid) { return this._req('POST', '/admin/api/processes/' + encodeURIComponent(pid) + '/kill', {}); }
  createWorkspace(dto) { return this._req('POST', '/admin/api/workspaces', dto); }
  updateWorkspace(alias, dto) { return this._req('PUT', '/admin/api/workspaces/' + encodeURIComponent(alias), dto); }
  deleteWorkspace(alias) { return this._req('DELETE', '/admin/api/workspaces/' + encodeURIComponent(alias)); }
  rotateOAuthSecret(mode) { return this._req('POST', '/admin/api/security/oauth/rotate-secret', { mode }); }
  revokePreviousOAuthSecret() { return this._req('POST', '/admin/api/security/oauth/revoke-previous-secret', {}); }
  revokeOAuthSessions() { return this._req('POST', '/admin/api/security/oauth/revoke-sessions', {}); }
  rotateToken(mode) { return this._req('POST', '/admin/api/security/token/rotate', { mode }); }
  revokePreviousToken() { return this._req('POST', '/admin/api/security/token/revoke-previous', {}); }
  validateSdlcBundle(path) { return this._req('POST', '/admin/api/settings/sdlc-bundle/validate', { path }); }
  updateSdlcBundle(path) { return this._req('PUT', '/admin/api/settings/sdlc-bundle', { path }); }
  getGeminiSkillTemplate() { return this._req('GET', '/admin/api/settings/gemini-skill'); }

  exportAuditJsonl() {
    if (typeof window !== 'undefined' && typeof document !== 'undefined') {
      window.location.assign('/admin/api/audit/export');
    }
    return Promise.resolve('/admin/api/audit/export');
  }
}
