import {
  el,
  canApproveForSession,
  formatCountdown,
  formatDiffLineText,
  formatHeartbeatText,
  getOAuthPayload
} from '../utils.js';

export function createApprovalsController(ctx) {
  const { ui, dom, toast, copyText } = ctx;

  async function handleResolve(id, decision, sessionScope, reason) {
    if (ui.busyActions.has('resolve:' + id)) return;
    ui.busyActions.add('resolve:' + id);
    try {
      await ctx.client.resolveApproval(id, { decision, sessionScope, reason });
      if (ui.approvalDrafts) ui.approvalDrafts.delete(id);
      toast(
        decision === 'reject' ? 'Request rejected' : decision === 'session' ? 'Approved and session rule created' : 'Approved once',
        decision === 'reject' ? 'warn' : 'ok'
      );
    } catch (err) {
      toast((err && err.message) || 'Failed to resolve approval', 'error');
    } finally {
      ui.busyActions.delete('resolve:' + id);
    }
  }

  function renderApprovals() {
    const st = ui.state;
    if (!st) return;
    const list = Array.isArray(st.pendingApprovals) ? st.pendingApprovals : [];
    const drafts = ui.approvalDrafts || (ui.approvalDrafts = new Map());
    const activeIds = new Set(list.map((a) => a.id));
    for (const key of Array.from(drafts.keys())) {
      if (!activeIds.has(key)) drafts.delete(key);
    }
    for (const key of Array.from(ui.activeFileIndexByApproval.keys())) {
      if (!activeIds.has(key)) ui.activeFileIndexByApproval.delete(key);
    }

    const activeEl = typeof document !== 'undefined' ? document.activeElement : null;
    let restoreFocus = null;
    if (activeEl && dom.approvalsList.contains(activeEl)) {
      const card = activeEl.closest('[data-approval-id]');
      const approvalId = card ? card.getAttribute('data-approval-id') : null;
      if (approvalId && activeEl.tagName === 'INPUT') {
        restoreFocus = {
          approvalId,
          tag: 'INPUT',
          selectionStart: activeEl.selectionStart,
          selectionEnd: activeEl.selectionEnd
        };
      } else if (approvalId && activeEl.tagName === 'SELECT') {
        restoreFocus = { approvalId, tag: 'SELECT' };
      }
    }

    dom.queueCountBadge.textContent = String(list.length);
    dom.approvalsEmpty.hidden = list.length > 0;

    const cards = [];
    for (const item of list) {
      const now = Date.now();
      const remainingMs = Math.max(0, new Date(item.expiresUtc).getTime() - now);
      const totalMs = (item.timeoutSeconds || 75) * 1000;
      const pct = Math.max(0, Math.min(100, (remainingMs / totalMs) * 100));
      const secLeft = remainingMs / 1000;
      const barColor = secLeft < 10 ? 'var(--rose-600)' : secLeft < 20 ? 'var(--amber-500)' : 'var(--teal-500)';

      const strip = el('div', { className: 'countdown-strip-track' }, [
        el('div', {
          className: 'countdown-strip-fill',
          'data-countdown-bar': item.id,
          style: 'width:' + pct.toFixed(1) + '%;background:' + barColor + ';'
        })
      ]);

      const metaChips = [
        el('span', { className: 'badge badge-neutral mono', textContent: item.tool })
      ];

      if (item.tool === 'apply_edits' && item.editPayload) {
        const editFiles = Array.isArray(item.editPayload.files) ? item.editPayload.files : [];
        const op = item.editPayload.dominantOp || 'EDIT';
        const opCls = op === 'DELETE' ? 'badge-rose-solid' : op === 'CREATE' ? 'badge-emerald' : op === 'OVERWRITE' ? 'badge-amber' : 'badge-teal';
        metaChips.push(el('span', { className: 'badge ' + opCls, textContent: op }));
        metaChips.push(el('span', { className: 'pill mono', textContent: item.workspace }));
        if (item.branch) {
          metaChips.push(el('span', { className: 'pill mono', textContent: item.branch }));
        }
        metaChips.push(el('span', {
          className: 'hint-text mono',
          textContent: editFiles.length + ' file(s) \u00B7 +' + (item.editPayload.totalAdditions || 0) + ' / -' + (item.editPayload.totalDeletions || 0) + ' lines'
        }));
        if (item.editPayload.atomicPreCheckOk) {
          metaChips.push(el('span', { className: 'badge badge-emerald', textContent: 'Atomic Pre-Check OK (SHA-256)' }));
        }
      } else if (item.tool === 'run_checks' && item.checkPayload) {
        metaChips.push(el('span', { className: 'pill mono', textContent: item.workspace }));
        if (item.branch) {
          metaChips.push(el('span', { className: 'pill mono', textContent: item.branch }));
        }
        metaChips.push(el('span', {
          className: 'badge badge-emerald',
          title: (item.checkPayload.guardrailRulesChecked || []).join('\n'),
          textContent: 'sdlc-guardrails.mjs: ' + (item.checkPayload.guardrailStatus || 'PASS')
        }));
      } else if (item.tool === 'oauth_authorize') {
        metaChips.push(el('span', { className: 'badge badge-rose', textContent: 'Manual Approval Required \u2014 Never Auto-Approved' }));
      }

      if (item.highRisk && item.tool !== 'oauth_authorize') {
        metaChips.push(el('span', { className: 'badge badge-rose', textContent: item.highRiskReason || 'High Risk' }));
      }

      const timerBox = el('div', { className: 'timer-box' }, [
        el('div', {
          className: 'timer-value mono tabular' + (secLeft < 10 ? ' timer-critical' : ''),
          'data-countdown-text': item.id,
          textContent: secLeft < 10 ? formatCountdown(remainingMs) + ' Auto-Rejecting...' : formatCountdown(remainingMs)
        }),
        el('div', {
          className: 'timer-hb mono',
          'data-heartbeat-text': item.id,
          textContent: formatHeartbeatText(item.lastHeartbeatUtc)
        })
      ]);

      const hdr = el('div', { className: 'approval-hdr' }, [
        el('div', { className: 'approval-meta' }, metaChips),
        timerBox
      ]);

      let bodyNode = null;
      const oauthPayload = getOAuthPayload(item);
      if (item.tool === 'apply_edits' && item.editPayload) {
        const files = Array.isArray(item.editPayload.files) ? item.editPayload.files : [];
        if (files.length === 0) {
          bodyNode = el('div', { className: 'tech-dark', style: 'padding:12px 14px;color:#a1a1aa;font-size:12px;' }, [
            el('span', { textContent: 'No file diff details provided.' })
          ]);
        } else {
          const activeIdx = Math.max(0, Math.min(files.length - 1, ui.activeFileIndexByApproval.get(item.id) || 0));
          const activeFile = files[activeIdx];

          const tabButtons = files.map((f, idx) => el('button', {
            type: 'button',
            className: 'diff-file-tab mono' + (idx === activeIdx ? ' active' : ''),
            onClick: () => { ui.activeFileIndexByApproval.set(item.id, idx); renderApprovals(); }
          }, [
            el('span', { className: 'badge ' + (f.op === 'DELETE' ? 'badge-rose-solid' : 'badge-teal'), textContent: f.op || 'EDIT' }),
            el('span', { textContent: f.path || '-' })
          ]));

          const fileTabsBar = el('div', { className: 'diff-file-tabs' }, tabButtons);
          const metaPathText = (activeFile.path || '-') + ' \u00B7 ' + (activeFile.encoding || 'UTF-8') + ' \u00B7 ' + (activeFile.lineEnding || '-');
          const metaBar = el('div', { className: 'diff-file-meta mono' }, [
            el('span', {
              className: 'truncate',
              style: 'min-width:0;flex:1 1 160px;',
              title: metaPathText,
              textContent: metaPathText
            }),
            el('div', { style: 'display:flex;align-items:center;gap:8px;flex-shrink:0;' }, [
              el('span', { textContent: (activeFile.baseFileHash || '-') + ' \u00B7 ' + (activeFile.hunkCount != null ? activeFile.hunkCount : 0) + ' hunk(s)' }),
              el('button', {
                type: 'button',
                className: 'btn btn-xs',
                textContent: 'Copy Diff',
                onClick: () => {
                  const diffTxt = Array.isArray(activeFile.diffLines) && activeFile.diffLines.length > 0
                    ? activeFile.diffLines.map((l) => formatDiffLineText(l)).join('\n')
                    : '';
                  const delTxt = Array.isArray(activeFile.deletePreviewLines) && activeFile.deletePreviewLines.length > 0
                    ? activeFile.deletePreviewLines.map((l, idx) => (idx + 1) + ': ' + l).join('\n')
                    : '';
                  const txt = activeFile.op === 'DELETE' ? (delTxt || diffTxt) : (diffTxt || delTxt);
                  copyText(txt);
                }
              })
            ])
          ]);

          const innerBody = [fileTabsBar, metaBar];
          if (activeFile.op === 'DELETE') {
            innerBody.push(el('div', { className: 'delete-warning-box' }, [
              el('div', { style: 'font-weight:700;margin-bottom:4px;', textContent: 'DELETE WARNING \u2014 Permanent File Removal' }),
              el('div', { className: 'mono', textContent: 'Path: ' + (activeFile.path || '-') + ' \u00B7 Size: ' + (activeFile.sizeBytes != null ? activeFile.sizeBytes : 0) + ' bytes \u00B7 ' + (activeFile.baseFileHash || '-') })
            ]));
            const delTable = el('table', { className: 'diff-table' });
            const delTbody = el('tbody');
            const previewLines = Array.isArray(activeFile.deletePreviewLines) ? activeFile.deletePreviewLines : [];
            if (previewLines.length === 0) {
              delTbody.appendChild(el('tr', { className: 'diff-row diff-ctx' }, [
                el('td', { className: 'diff-ln', textContent: '' }),
                el('td', { textContent: '(Empty file)' })
              ]));
            } else {
              previewLines.forEach((line, idx) => {
                delTbody.appendChild(el('tr', { className: 'diff-row diff-del' }, [
                  el('td', { className: 'diff-ln', textContent: String(idx + 1) }),
                  el('td', { textContent: String(line) })
                ]));
              });
            }
            delTable.appendChild(delTbody);
            innerBody.push(el('div', { className: 'diff-scroll' }, [delTable]));
          } else {
            const table = el('table', { className: 'diff-table' });
            const tbody = el('tbody');
            for (const line of (activeFile.diffLines || [])) {
              const rowCls = line.type === 'hunk' ? 'diff-hunk' : line.type === 'add' ? 'diff-add' : line.type === 'del' ? 'diff-del' : 'diff-ctx';
              tbody.appendChild(el('tr', { className: 'diff-row ' + rowCls }, [
                el('td', { className: 'diff-ln', textContent: line.oldNum != null ? String(line.oldNum) : '' }),
                el('td', { className: 'diff-ln', textContent: line.newNum != null ? String(line.newNum) : '' }),
                el('td', { textContent: formatDiffLineText(line) })
              ]));
            }
            table.appendChild(tbody);
            innerBody.push(el('div', { className: 'diff-scroll' }, [table]));
          }
          bodyNode = el('div', { className: 'tech-dark' }, innerBody);
        }
      } else if (item.tool === 'run_checks' && item.checkPayload) {
        const cp = item.checkPayload;
        bodyNode = el('div', { className: 'tech-dark inspect-kv' }, [
          el('div', { className: 'inspect-k', textContent: 'Executable' }),
          el('div', { className: 'inspect-v mono' }, [
            el('span', { textContent: (cp.executable || '') + ' ' }),
            el('span', { className: 'badge badge-teal', textContent: 'Direct ArgumentList \u00B7 No Shell \u00B7 Scrubbed Env' })
          ]),
          el('div', { className: 'inspect-k', textContent: 'Arguments' }),
          el('div', { className: 'inspect-v mono', textContent: (cp.arguments || []).join(' ') }),
          el('div', { className: 'inspect-k', textContent: 'Working Dir' }),
          el('div', { className: 'inspect-v mono', textContent: cp.workingDir || '-' }),
          el('div', { className: 'inspect-k', textContent: 'Process Guard' }),
          el('div', { className: 'inspect-v mono', textContent: (st.host && st.host.processGuardKind) || '-' })
        ]);
      } else if (item.tool === 'oauth_authorize' && oauthPayload) {
        const op = oauthPayload;
        bodyNode = el('div', { className: 'tech-dark inspect-kv' }, [
          el('div', { className: 'inspect-k', textContent: 'Client' }),
          el('div', { className: 'inspect-v mono', textContent: op.clientName || '-' }),
          el('div', { className: 'inspect-k', textContent: 'Client ID' }),
          el('div', { className: 'inspect-v mono', textContent: op.clientId || '-' }),
          el('div', { className: 'inspect-k', textContent: 'Redirect Host' }),
          el('div', { className: 'inspect-v mono', textContent: op.redirectHost || '-' }),
          el('div', { className: 'inspect-k', textContent: 'Redirect URI' }),
          el('div', { className: 'inspect-v mono', textContent: op.redirectUri || '-' }),
          el('div', { className: 'inspect-k', textContent: 'PKCE & Scope' }),
          el('div', { className: 'inspect-v mono', textContent: 'PKCE: ' + (op.pkceMethod || 'S256') + ' Verified \u00B7 Scope: ' + (op.scope || 'mcp:tools') }),
          el('div', { className: 'inspect-k', textContent: 'Source IP' }),
          el('div', { className: 'inspect-v mono', textContent: op.sourceIp || '-' }),
          el('div', { className: 'inspect-k', textContent: 'Token Policy' }),
          el('div', { className: 'inspect-v mono', textContent: 'Access ' + (op.accessTokenTtlHours != null ? op.accessTokenTtlHours : 24) + 'h \u00B7 Refresh ' + (op.refreshTokenTtlDays != null ? op.refreshTokenTtlDays : 30) + 'd (Auto-Rotate)' })
        ]);
      }

      const draft = drafts.get(item.id) || { reason: '', scope: null };

      const reasonInput = el('input', {
        type: 'text',
        className: 'input',
        style: 'width:100%;',
        placeholder: item.tool === 'oauth_authorize'
          ? 'Optional rejection note...'
          : 'Rejection reason / correction guidance for MCP client (optional)...',
        'aria-label': 'Optional rejection reason',
        onInput: (e) => {
          const cur = drafts.get(item.id) || { reason: '', scope: null };
          cur.reason = e.target.value;
          drafts.set(item.id, cur);
        }
      });
      reasonInput.value = draft.reason || '';

      const btnOnce = el('button', {
        type: 'button',
        className: 'btn btn-emerald',
        textContent: item.tool === 'oauth_authorize' ? 'Approve Connection' : 'Approve Once',
        onClick: () => handleResolve(item.id, 'once', null, reasonInput.value)
      });

      const btnGroup = [btnOnce];

      if (canApproveForSession(item)) {
        const validScopes = item.sessionScopeOptions.map((o) => o.scope);
        const selectedScope = draft.scope && validScopes.includes(draft.scope)
          ? draft.scope
          : validScopes[0];
        const scopeOpts = item.sessionScopeOptions.map((o) => el('option', {
          value: o.scope,
          selected: o.scope === selectedScope,
          textContent: o.label
        }));
        const scopeSelect = el('select', {
          className: 'select',
          'aria-label': 'Session approval scope',
          onChange: (e) => {
            const cur = drafts.get(item.id) || { reason: '', scope: null };
            cur.scope = e.target.value;
            drafts.set(item.id, cur);
          }
        }, scopeOpts);
        scopeSelect.value = selectedScope;

        const btnSession = el('button', {
          type: 'button',
          className: 'btn btn-teal',
          textContent: 'Approve for Session',
          onClick: () => handleResolve(item.id, 'session', scopeSelect.value, reasonInput.value)
        });
        btnGroup.push(btnSession);
        btnGroup.push(scopeSelect);
      }

      const btnReject = el('button', {
        type: 'button',
        className: 'btn btn-rose',
        textContent: 'Reject',
        onClick: () => handleResolve(item.id, 'reject', null, reasonInput.value)
      });

      const footer = el('div', { className: 'approval-footer' }, [
        reasonInput,
        el('div', { className: 'approval-actions' }, [
          el('div', { className: 'approval-btn-group' }, btnGroup),
          btnReject
        ])
      ]);

      cards.push(el('article', { className: 'approval-card', 'data-approval-id': item.id }, [
        strip, hdr, bodyNode, footer
      ]));
    }

    dom.approvalsList.replaceChildren(...cards);

    if (restoreFocus && activeIds.has(restoreFocus.approvalId)) {
      const targetCard = Array.from(dom.approvalsList.children).find(
        (node) => node.getAttribute('data-approval-id') === restoreFocus.approvalId
      );
      const targetEl = targetCard ? targetCard.querySelector(restoreFocus.tag.toLowerCase()) : null;
      if (targetEl && typeof targetEl.focus === 'function') {
        targetEl.focus({ preventScroll: true });
        if (restoreFocus.tag === 'INPUT' && restoreFocus.selectionStart != null && typeof targetEl.setSelectionRange === 'function') {
          try { targetEl.setSelectionRange(restoreFocus.selectionStart, restoreFocus.selectionEnd); } catch (_) { /* ignore */ }
        }
      }
    }
  }

  return {
    renderApprovals,
    handleResolve
  };
}
