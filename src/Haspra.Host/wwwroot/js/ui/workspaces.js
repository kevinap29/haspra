import { el, isValidAlias, validateRootPath } from '../utils.js';

export function createWorkspacesController(ctx) {
  const { ui, dom, toast } = ctx;

  async function handleUpdateWorkspace(alias, patch) {
    const ws = ui.state && Array.isArray(ui.state.workspaces)
      ? ui.state.workspaces.find((w) => w.alias === alias)
      : null;
    const fullDto = ws ? {
      rootPath: ws.rootPath,
      enabled: ws.enabled,
      policy: ws.policy,
      autoApproveOverride: ws.autoApproveOverride,
      protectedBranches: Array.isArray(ws.protectedBranches) ? ws.protectedBranches : [],
      ...patch
    } : { ...patch };
    try {
      await ctx.client.updateWorkspace(alias, fullDto);
      toast('Workspace "' + alias + '" updated', 'ok');
    } catch (err) {
      toast((err && err.message) || 'Failed to update workspace', 'error');
      renderWorkspaces();
    }
  }

  async function handleDeleteWorkspace(alias) {
    try {
      await ctx.client.deleteWorkspace(alias);
      ui.confirmRemoveAlias = null;
      toast('Workspace "' + alias + '" removed', 'warn');
    } catch (err) {
      toast((err && err.message) || 'Failed to remove workspace', 'error');
    }
  }

  function openWorkspaceModal(ws) {
    ui.editingWorkspaceAlias = ws ? ws.alias : null;
    dom.wsFormError.hidden = true;
    dom.wsDlgTitle.textContent = ws ? 'Edit Workspace: ' + ws.alias : 'Add Workspace';
    dom.wsAlias.value = ws ? ws.alias : '';
    dom.wsAlias.disabled = Boolean(ws);
    dom.wsRootPath.value = ws ? ws.rootPath : '';
    dom.wsPolicy.value = ws ? ws.policy : 'AskApprove';
    dom.wsAutoOverride.value = ws ? ws.autoApproveOverride : 'FollowGlobal';
    dom.wsBranches.value = ws ? (ws.protectedBranches || []).join(', ') : 'main, master, production';
    dom.wsEnabled.checked = ws ? Boolean(ws.enabled) : true;
    dom.dlgWorkspace.showModal();
    (ws ? dom.wsRootPath : dom.wsAlias).focus();
  }

  function renderSdlcPreview(dto) {
    if (!dto) {
      dom.sdlcPreviewBox.hidden = true;
      dom.sdlcPreviewBox.replaceChildren();
      return;
    }
    const statusClass = dto.status === 'Linked'
      ? 'badge badge-emerald'
      : dto.status === 'SilentSkip'
        ? 'badge badge-neutral'
        : 'badge badge-rose';
    const headerRow = el('div', { style: 'display:flex;align-items:center;justify-content:space-between;gap:8px;' }, [
      el('span', { style: 'color:var(--text-secondary);', textContent: 'Validation Result' }),
      el('span', { className: statusClass, textContent: dto.status || 'Unknown' })
    ]);
    const nodeBadgeClass = !dto.directoryExists
      ? 'badge badge-neutral'
      : dto.nodeAvailable
        ? 'badge badge-emerald'
        : 'badge badge-rose';
    const nodeBadgeText = !dto.directoryExists
      ? 'node: -'
      : 'node: ' + (dto.nodeAvailable ? 'OK' : 'No');
    const chips = el('div', { className: 'chips-wrap' }, [
      el('span', { className: dto.hasGuardrailsScript ? 'badge badge-emerald' : 'badge badge-neutral', textContent: 'guardrails: ' + (dto.hasGuardrailsScript ? 'OK' : 'No') }),
      el('span', { className: dto.hasVerifyGateScript ? 'badge badge-emerald' : 'badge badge-neutral', textContent: 'verify-gate: ' + (dto.hasVerifyGateScript ? 'OK' : 'No') }),
      el('span', { className: nodeBadgeClass, textContent: nodeBadgeText }),
      el('span', { className: dto.hasAgentsDir ? 'badge badge-teal' : 'badge badge-neutral', textContent: 'agents: ' + (dto.hasAgentsDir ? 'OK' : 'No') }),
      el('span', { className: dto.hasRulesDir ? 'badge badge-teal' : 'badge badge-neutral', textContent: 'rules: ' + (dto.hasRulesDir ? 'OK' : 'No') }),
      el('span', { className: dto.hasSkillsDir ? 'badge badge-teal' : 'badge badge-neutral', textContent: 'skills: ' + (dto.hasSkillsDir ? 'OK' : 'No') })
    ]);
    const nodes = [headerRow, chips];
    if (dto.resolvedRootPath) {
      nodes.push(el('div', { className: 'hint-text mono truncate', textContent: 'Resolved: ' + dto.resolvedRootPath, title: dto.resolvedRootPath }));
    }
    if (dto.warning) {
      nodes.push(el('div', { className: 'hint-text sdlc-warning', textContent: dto.warning }));
    }
    dom.sdlcPreviewBox.replaceChildren(...nodes);
    dom.sdlcPreviewBox.hidden = false;
  }

  function openSdlcBundleModal() {
    const currentPath = (ui.state && ui.state.host && ui.state.host.sdlcBundlePath) || '';
    dom.sdlcBundlePath.value = currentPath;
    dom.sdlcFormError.hidden = true;
    dom.sdlcPreviewBox.hidden = true;
    dom.sdlcPreviewBox.replaceChildren();
    dom.btnSdlcTest.disabled = false;
    dom.btnSdlcSave.disabled = false;
    dom.dlgSdlcBundle.showModal();
    dom.sdlcBundlePath.focus();
  }

  async function runSdlcPathTest() {
    dom.sdlcFormError.hidden = true;
    dom.btnSdlcTest.disabled = true;
    try {
      const res = await ctx.client.validateSdlcBundle(dom.sdlcBundlePath.value.trim());
      renderSdlcPreview(res);
      if (!res.isValid && res.error) {
        dom.sdlcFormError.textContent = res.error;
        dom.sdlcFormError.hidden = false;
      }
    } catch (err) {
      dom.sdlcFormError.textContent = (err && err.message) || 'Failed to validate path';
      dom.sdlcFormError.hidden = false;
    } finally {
      dom.btnSdlcTest.disabled = false;
    }
  }

  function renderWorkspaces() {
    const st = ui.state;
    if (!st) return;

    const workspaces = Array.isArray(st.workspaces) ? st.workspaces : [];
    if (workspaces.length === 0) {
      dom.workspacesGrid.replaceChildren(
        el('div', { className: 'empty-state', style: 'grid-column:1 / -1;' }, [
          el('div', { textContent: 'No workspaces registered yet. Click "+ Add Workspace" to allowlist a local directory.' })
        ])
      );
    } else {
      const cards = workspaces.map((ws) => {
        const switchBtn = el('button', {
          type: 'button',
          className: 'switch-btn',
          role: 'switch',
          'aria-checked': String(ws.enabled),
          'aria-label': 'Toggle workspace ' + ws.alias,
          onClick: () => handleUpdateWorkspace(ws.alias, { enabled: !ws.enabled })
        }, [el('span', { className: 'switch-knob' })]);

        const branchText = ws.currentBranch
          ? 'branch: ' + ws.currentBranch + (ws.isOnProtectedBranch ? ' (WRITE LOCKED)' : '')
          : 'not a git repository';
        const branchBadge = el('span', {
          className: 'badge ' + (ws.isOnProtectedBranch ? 'badge-rose' : ws.currentBranch ? 'badge-teal' : 'badge-neutral'),
          textContent: branchText
        });

        const gitignoreBadge = el('span', {
          className: 'badge badge-neutral',
          textContent: 'Nested .gitignore: ' + (ws.gitignoreFileCount || 0) + ' files \u00B7 ' + (ws.gitignoreRuleCount || 0) + ' rules'
        });

        const policySel = el('select', {
          className: 'select',
          style: 'width:100%;',
          'aria-label': 'Policy for ' + ws.alias,
          onChange: (e) => handleUpdateWorkspace(ws.alias, { policy: e.target.value })
        }, [
          el('option', { value: 'AskApprove', selected: ws.policy === 'AskApprove', textContent: 'AskApprove' }),
          el('option', { value: 'ReadOnly', selected: ws.policy === 'ReadOnly', textContent: 'ReadOnly' })
        ]);

        const overrideSel = el('select', {
          className: 'select',
          style: 'width:100%;',
          title: 'Gate 3 precedence: AlwaysAsk overrides Global Safe/Full; Safe caps Global Full at Safe',
          'aria-label': 'Auto-Approve override for ' + ws.alias,
          onChange: (e) => handleUpdateWorkspace(ws.alias, { autoApproveOverride: e.target.value })
        }, [
          el('option', { value: 'FollowGlobal', selected: ws.autoApproveOverride === 'FollowGlobal', textContent: 'FollowGlobal' }),
          el('option', { value: 'AlwaysAsk', selected: ws.autoApproveOverride === 'AlwaysAsk', textContent: 'AlwaysAsk' }),
          el('option', { value: 'Safe', selected: ws.autoApproveOverride === 'Safe', textContent: 'Safe (Cap)' })
        ]);

        const branchChips = (ws.protectedBranches || []).map((b) => el('span', { className: 'badge badge-neutral mono', textContent: b }));

        let footerRight;
        if (ui.confirmRemoveAlias === ws.alias) {
          footerRight = el('div', { style: 'display:flex;align-items:center;gap:6px;' }, [
            el('span', { className: 'hint-text', textContent: 'Confirm?' }),
            el('button', {
              type: 'button',
              className: 'btn btn-xs btn-rose',
              textContent: 'Remove',
              onClick: () => handleDeleteWorkspace(ws.alias)
            }),
            el('button', {
              type: 'button',
              className: 'btn btn-xs',
              textContent: 'Cancel',
              onClick: () => { ui.confirmRemoveAlias = null; renderWorkspaces(); }
            })
          ]);
        } else {
          footerRight = el('button', {
            type: 'button',
            className: 'btn btn-xs btn-rose-outline',
            textContent: 'Remove',
            onClick: () => { ui.confirmRemoveAlias = ws.alias; renderWorkspaces(); }
          });
        }

        return el('article', { className: 'ws-card' }, [
          el('div', { className: 'ws-card-hdr' }, [
            el('div', { style: 'display:flex;align-items:center;gap:8px;min-width:0;' }, [
              el('strong', { className: 'mono truncate', style: 'font-size:14px;', title: ws.alias, textContent: ws.alias }),
              el('span', { className: 'badge ' + (ws.enabled ? 'badge-emerald' : 'badge-neutral'), textContent: ws.enabled ? 'Enabled' : 'Disabled' })
            ]),
            switchBtn
          ]),
          el('div', { className: 'mono break-all hint-text', textContent: ws.rootPath }),
          el('div', { className: 'chips-wrap' }, [branchBadge, gitignoreBadge]),
          el('div', { className: 'ws-controls-grid' }, [
            el('div', null, [
              el('span', { className: 'field-label', textContent: 'Policy' }),
              policySel
            ]),
            el('div', null, [
              el('span', { className: 'field-label', textContent: 'Auto-Approve Override' }),
              overrideSel
            ])
          ]),
          el('div', null, [
            el('span', { className: 'field-label', textContent: 'Protected Branches' }),
            el('div', { className: 'chips-wrap' }, branchChips)
          ]),
          el('div', { style: 'display:flex;align-items:center;justify-content:space-between;padding-top:6px;border-top:1px solid var(--border);' }, [
            el('button', {
              type: 'button',
              className: 'btn btn-xs',
              textContent: 'Edit',
              onClick: () => openWorkspaceModal(ws)
            }),
            footerRight
          ])
        ]);
      });

      dom.workspacesGrid.replaceChildren(...cards);
    }

    dom.guardrailDenylist.replaceChildren(
      ...(st.hardGuardrails || []).map((pat) => el('span', { className: 'badge badge-rose mono', textContent: pat }))
    );
    const sdlcStatus = (st.host && st.host.sdlcGuardrailStatus) || 'Unknown';
    const sdlcPath = (st.host && st.host.sdlcBundlePath) || '';
    dom.guardrailSdlcStatus.textContent = sdlcPath
      ? sdlcStatus + ' \u00B7 ' + sdlcPath
      : sdlcStatus + ' \u00B7 Not configured';
    dom.guardrailSdlcStatus.title = sdlcPath
      ? sdlcStatus + ' \u00B7 ' + sdlcPath + ' (sdlc-guardrails.mjs Fail-Closed)'
      : sdlcStatus + ' \u00B7 No SDLC bundle configured';
    dom.guardrailAllowedHosts.replaceChildren(
      ...((st.host && st.host.allowedHosts) || []).map((h) => el('span', { className: 'badge badge-neutral mono', textContent: h }))
    );
  }

  function bind() {
    dom.wsForm.addEventListener('submit', async (e) => {
      e.preventDefault();
      const alias = dom.wsAlias.value.trim();
      const rootPath = dom.wsRootPath.value.trim();
      const branches = dom.wsBranches.value.split(',').map((s) => s.trim()).filter(Boolean);
      const dto = {
        alias,
        rootPath,
        policy: dom.wsPolicy.value,
        autoApproveOverride: dom.wsAutoOverride.value,
        protectedBranches: branches.length ? branches : ['main', 'master', 'production'],
        enabled: dom.wsEnabled.checked
      };
      if (!ui.editingWorkspaceAlias && !isValidAlias(alias)) {
        dom.wsFormError.textContent = 'Alias must match ^[a-z0-9][a-z0-9-]{1,31}$';
        dom.wsFormError.hidden = false;
        return;
      }
      const pathErr = validateRootPath(rootPath);
      if (pathErr) {
        dom.wsFormError.textContent = pathErr;
        dom.wsFormError.hidden = false;
        return;
      }
      try {
        if (ui.editingWorkspaceAlias) {
          await ctx.client.updateWorkspace(ui.editingWorkspaceAlias, dto);
          toast('Workspace "' + ui.editingWorkspaceAlias + '" saved', 'ok');
        } else {
          await ctx.client.createWorkspace(dto);
          toast('Workspace "' + alias + '" added', 'ok');
        }
        dom.dlgWorkspace.close();
      } catch (err) {
        dom.wsFormError.textContent = (err && err.message) || 'Validation failed';
        dom.wsFormError.hidden = false;
      }
    });

    dom.sdlcForm.addEventListener('submit', async (e) => {
      e.preventDefault();
      dom.sdlcFormError.hidden = true;
      dom.btnSdlcSave.disabled = true;
      try {
        const res = await ctx.client.updateSdlcBundle(dom.sdlcBundlePath.value.trim());
        if (ui.state && ui.state.host) {
          ui.state.host.sdlcBundlePath = res.normalizedStoredPath || null;
          ui.state.host.sdlcGuardrailStatus = res.status || 'Unknown';
          ctx.renderHeaderAndBanners();
          renderWorkspaces();
        }
        dom.dlgSdlcBundle.close();
        if (res.warning) {
          toast(res.warning, 'warn');
        } else {
          toast(
            res.normalizedStoredPath
              ? 'SDLC bundle updated & applied live (' + res.status + ')'
              : 'SDLC bundle cleared (SilentSkip)',
            'ok'
          );
        }
      } catch (err) {
        dom.sdlcFormError.textContent = (err && err.message) || 'Failed to save SDLC bundle path';
        dom.sdlcFormError.hidden = false;
      } finally {
        dom.btnSdlcSave.disabled = false;
      }
    });

    dom.btnAddWorkspace.addEventListener('click', () => openWorkspaceModal(null));
    document.getElementById('btn-ws-close-x').addEventListener('click', () => dom.dlgWorkspace.close());
    document.getElementById('btn-ws-cancel').addEventListener('click', () => dom.dlgWorkspace.close());
    dom.btnConfigureSdlc.addEventListener('click', () => openSdlcBundleModal());
    document.getElementById('btn-sdlc-close-x').addEventListener('click', () => dom.dlgSdlcBundle.close());
    document.getElementById('btn-sdlc-cancel').addEventListener('click', () => dom.dlgSdlcBundle.close());
    document.getElementById('btn-sdlc-use-gemini').addEventListener('click', () => {
      dom.sdlcBundlePath.value = '~/.gemini';
      runSdlcPathTest();
    });
    document.getElementById('btn-sdlc-clear').addEventListener('click', () => {
      dom.sdlcBundlePath.value = '';
      runSdlcPathTest();
    });
    dom.btnSdlcTest.addEventListener('click', () => runSdlcPathTest());
    dom.sdlcBundlePath.addEventListener('input', () => {
      dom.sdlcFormError.hidden = true;
      dom.sdlcPreviewBox.hidden = true;
      dom.sdlcPreviewBox.replaceChildren();
    });
  }

  return {
    renderWorkspaces,
    openWorkspaceModal,
    openSdlcBundleModal,
    bind
  };
}
