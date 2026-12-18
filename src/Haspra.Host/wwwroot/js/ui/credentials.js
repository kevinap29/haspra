import { formatCountdown, formatDateTime, getOAuthStatus } from '../utils.js';

export function createCredentialsController(ctx) {
  const { ui, dom, toast, copyText } = ctx;

  function renderCredentials() {
    const st = ui.state;
    if (!st || !st.tokenStatus) return;
    const ts = st.tokenStatus;
    const oauth = getOAuthStatus(ts);
    const host = st.host || {};

    dom.oauthMcpUrl.textContent = host.mcpPublicUrl || '-';
    if (oauth) {
      dom.oauthClientId.textContent = oauth.clientId || '-';
      dom.oauthSecretFp.textContent = oauth.clientSecretFingerprint || '-';
      dom.oauthSessionsBadge.textContent = 'Active Sessions: ' + (oauth.activeSessionsCount != null ? oauth.activeSessionsCount : 0);
      const accessH = oauth.accessTokenTtlHours != null ? oauth.accessTokenTtlHours : 24;
      const refreshD = oauth.refreshTokenTtlDays != null ? oauth.refreshTokenTtlDays : 30;
      const adminPort = host.adminPort != null ? host.adminPort : 5101;
      dom.oauthTokenPolicy.textContent = 'Access ' + accessH + 'h \u00B7 Refresh ' + refreshD + 'd \u00B7 Local (:' + adminPort + ')';

      if (oauth.previousClientSecretExpiresUtc) {
        const rem = Math.max(0, new Date(oauth.previousClientSecretExpiresUtc).getTime() - Date.now());
        dom.oauthGraceBox.hidden = rem <= 0;
        dom.oauthGraceTimer.textContent = formatCountdown(rem);
      } else {
        dom.oauthGraceBox.hidden = true;
      }
    } else {
      dom.oauthClientId.textContent = '-';
      dom.oauthSecretFp.textContent = '-';
      dom.oauthTokenPolicy.textContent = '-';
      dom.oauthSessionsBadge.textContent = 'Active Sessions: 0';
      dom.oauthGraceBox.hidden = true;
    }

    dom.tokenFp.textContent = ts.activeFingerprint || '-';
    dom.tokenStorage.textContent = ts.storageKind || '-';
    dom.tokenCreated.textContent = formatDateTime(ts.createdUtc);
    dom.tokenLastUsed.textContent = formatDateTime(ts.lastUsedUtc);

    if (ts.previousExpiresUtc) {
      const rem = Math.max(0, new Date(ts.previousExpiresUtc).getTime() - Date.now());
      dom.tokenGraceBox.hidden = rem <= 0;
      dom.tokenGraceTimer.textContent = formatCountdown(rem);
    } else {
      dom.tokenGraceBox.hidden = true;
    }
  }

  function showOAuthReveal(res) {
    dom.revealOAuthUrl.value = (res && res.mcpEndpointUrl) || '';
    dom.revealOAuthClientId.value = (res && res.clientId) || '';
    dom.revealOAuthSecret.value = (res && res.plaintextClientSecret) || '';
    dom.oauthRevealAck.checked = false;
    dom.btnOAuthRevealClose.disabled = true;
    dom.dlgOAuthReveal.showModal();
  }

  function showTokenReveal(res) {
    const tok = (res && res.plaintextToken) || '';
    dom.revealTokenValue.value = tok;
    dom.revealTokenHeader.value = 'Authorization: Bearer ' + tok;
    dom.tokenRevealAck.checked = false;
    dom.btnTokenRevealClose.disabled = true;
    dom.dlgTokenReveal.showModal();
  }

  function openRevokeConfirm(action, title, desc) {
    ui.pendingRevokeAction = action;
    dom.revokeDlgTitle.textContent = title;
    dom.revokeDlgDesc.textContent = desc;
    dom.dlgRevokeConfirm.showModal();
  }

  function bind() {
    document.getElementById('btn-copy-mcp-url').addEventListener('click', () => {
      const val = dom.oauthMcpUrl.textContent;
      if (val && val !== '-') copyText(val);
    });
    document.getElementById('btn-copy-client-id').addEventListener('click', () => {
      const val = dom.oauthClientId.textContent;
      if (val && val !== '-') copyText(val);
    });

    document.getElementById('btn-oauth-rotate-grace').addEventListener('click', async () => {
      try {
        const res = await ctx.client.rotateOAuthSecret('grace_10m');
        showOAuthReveal(res);
        toast('OAuth client secret rotated (10m grace period)', 'ok');
      } catch (err) {
        toast((err && err.message) || 'Failed to rotate OAuth client secret', 'error');
      }
    });
    document.getElementById('btn-oauth-revoke-now').addEventListener('click', () => {
      openRevokeConfirm(
        'oauth_secret_now',
        'Immediate Revoke OAuth Client Secret',
        'Immediately invalidates the current OAuth client secret and generates a new one. Existing active sessions remain valid until revoked.'
      );
    });
    document.getElementById('btn-oauth-revoke-sessions').addEventListener('click', () => {
      openRevokeConfirm(
        'oauth_sessions',
        'Revoke All OAuth 2.1 Sessions',
        'Immediately invalidates all active OAuth access tokens (24h) and refresh tokens (30d). Connected OAuth MCP clients will need to re-authorize.'
      );
    });
    document.getElementById('btn-oauth-revoke-prev').addEventListener('click', async () => {
      try {
        await ctx.client.revokePreviousOAuthSecret();
        toast('Previous OAuth secret revoked immediately', 'warn');
      } catch (err) {
        toast((err && err.message) || 'Failed to revoke previous OAuth secret', 'error');
      }
    });

    document.getElementById('btn-token-rotate-grace').addEventListener('click', async () => {
      try {
        const res = await ctx.client.rotateToken('grace_10m');
        showTokenReveal(res);
        toast('Static PAT rotated (10m grace period)', 'ok');
      } catch (err) {
        toast((err && err.message) || 'Failed to rotate Static PAT', 'error');
      }
    });
    document.getElementById('btn-token-revoke-now').addEventListener('click', () => {
      openRevokeConfirm(
        'pat_now',
        'Immediate Revoke & Rotate Static Token',
        'Immediately invalidates the current Static PAT (401 Unauthorized) and issues a new 256-bit bearer token.'
      );
    });
    document.getElementById('btn-token-revoke-prev').addEventListener('click', async () => {
      try {
        await ctx.client.revokePreviousToken();
        toast('Previous Static PAT revoked immediately', 'warn');
      } catch (err) {
        toast((err && err.message) || 'Failed to revoke previous Static PAT', 'error');
      }
    });

    document.getElementById('btn-revoke-cancel').addEventListener('click', () => dom.dlgRevokeConfirm.close());
    document.getElementById('btn-revoke-confirm').addEventListener('click', async () => {
      const act = ui.pendingRevokeAction;
      ui.pendingRevokeAction = null;
      dom.dlgRevokeConfirm.close();
      try {
        if (act === 'oauth_secret_now') {
          const res = await ctx.client.rotateOAuthSecret('revoke_now');
          showOAuthReveal(res);
          toast('OAuth client secret revoked & rotated immediately', 'warn');
        } else if (act === 'oauth_sessions') {
          await ctx.client.revokeOAuthSessions();
          toast('All OAuth sessions revoked', 'warn');
        } else if (act === 'pat_now') {
          const res = await ctx.client.rotateToken('revoke_now');
          showTokenReveal(res);
          toast('Static PAT revoked & rotated immediately', 'warn');
        }
      } catch (err) {
        toast((err && err.message) || 'Revocation action failed', 'error');
      }
    });

    /* Reveal Modals Copy & Ack */
    dom.oauthRevealAck.addEventListener('change', () => {
      dom.btnOAuthRevealClose.disabled = !dom.oauthRevealAck.checked;
    });
    dom.btnOAuthRevealClose.addEventListener('click', () => dom.dlgOAuthReveal.close());
    dom.dlgOAuthReveal.addEventListener('cancel', (e) => { if (!dom.oauthRevealAck.checked) e.preventDefault(); });
    document.getElementById('btn-copy-reveal-url').addEventListener('click', () => copyText(dom.revealOAuthUrl.value, dom.revealOAuthUrl));
    document.getElementById('btn-copy-reveal-id').addEventListener('click', () => copyText(dom.revealOAuthClientId.value, dom.revealOAuthClientId));
    document.getElementById('btn-copy-reveal-secret').addEventListener('click', () => copyText(dom.revealOAuthSecret.value, dom.revealOAuthSecret));
    document.getElementById('btn-copy-reveal-all').addEventListener('click', () => {
      const bundle = 'MCP Server URL: ' + dom.revealOAuthUrl.value + '\nClient ID: ' + dom.revealOAuthClientId.value + '\nClient secret: ' + dom.revealOAuthSecret.value;
      copyText(bundle);
    });

    dom.tokenRevealAck.addEventListener('change', () => {
      dom.btnTokenRevealClose.disabled = !dom.tokenRevealAck.checked;
    });
    dom.btnTokenRevealClose.addEventListener('click', () => dom.dlgTokenReveal.close());
    dom.dlgTokenReveal.addEventListener('cancel', (e) => { if (!dom.tokenRevealAck.checked) e.preventDefault(); });
    document.getElementById('btn-copy-reveal-token').addEventListener('click', () => copyText(dom.revealTokenValue.value, dom.revealTokenValue));
    document.getElementById('btn-copy-reveal-header').addEventListener('click', () => copyText(dom.revealTokenHeader.value, dom.revealTokenHeader));
  }

  return {
    renderCredentials,
    bind
  };
}
