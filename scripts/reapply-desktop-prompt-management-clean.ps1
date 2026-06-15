$desktopRoot = 'D:\Job\self\Yubo.AI.Claw.Desktop'
$backupRoot = 'D:\Job\self\Yubo.AI.Claw\desktop-repair-backup'
$utf8NoBom = New-Object System.Text.UTF8Encoding($false)

function Backup-CurrentFile([string]$relativePath) {
    $source = Join-Path $desktopRoot $relativePath
    $target = Join-Path $backupRoot $relativePath
    $targetDir = Split-Path -Parent $target
    if (-not (Test-Path $targetDir)) {
        New-Item -ItemType Directory -Path $targetDir -Force | Out-Null
    }

    Copy-Item -LiteralPath $source -Destination $target -Force
}

function Get-HeadText([string]$relativePath) {
    $lines = git -C $desktopRoot show "HEAD:$relativePath"
    return [string]::Join("`n", $lines)
}

function Write-Utf8NoBom([string]$relativePath, [string]$content) {
    $path = Join-Path $desktopRoot $relativePath
    [System.IO.File]::WriteAllText($path, $content, $utf8NoBom)
}

function Normalize-Lf([string]$value) {
    return $value.Replace("`r`n", "`n")
}

function Replace-ExactText([string]$content, [string]$oldValue, [string]$newValue, [string]$label) {
    $normalizedContent = Normalize-Lf $content
    $normalizedOld = Normalize-Lf $oldValue
    $normalizedNew = Normalize-Lf $newValue

    if (-not $normalizedContent.Contains($normalizedOld)) {
        throw "Expected snippet was not found for $label"
    }

    return $normalizedContent.Replace($normalizedOld, $normalizedNew)
}

function Replace-RegexText([string]$content, [string]$pattern, [string]$replacement, [string]$label) {
    $normalizedContent = Normalize-Lf $content
    $normalizedReplacement = Normalize-Lf $replacement
    $options = [System.Text.RegularExpressions.RegexOptions]::Singleline
    $regex = [System.Text.RegularExpressions.Regex]::new($pattern, $options)

    if (-not $regex.IsMatch($normalizedContent)) {
        throw "Expected regex was not found for $label"
    }

    return $regex.Replace($normalizedContent, $normalizedReplacement, 1)
}

$workspacePath = 'src/stores/workspace.ts'
Backup-CurrentFile $workspacePath
$workspaceContent = Get-HeadText $workspacePath
$workspaceContent = Replace-ExactText $workspaceContent @'
export type WorkspaceDrawer = 'settings' | 'skill-store' | null;
'@ @'
export type WorkspaceDrawer = 'settings' | 'skill-store' | 'prompt-studio' | null;
'@ 'workspace drawer type'
Write-Utf8NoBom $workspacePath $workspaceContent

$chatPath = 'src/stores/chat.ts'
Backup-CurrentFile $chatPath
$chatContent = Get-HeadText $chatPath
$chatContent = Replace-ExactText $chatContent @'
import { useSkillStore } from './skill';
'@ @'
import { usePromptManagementStore } from './promptManagement';
'@ 'chat import'
$chatContent = Replace-ExactText $chatContent @'
      // Inject enabled skill context
      const enabledSkills = useSkillStore.getState().skills.filter((s) => s.enabled && s.content);
      let messageText = text;
      if (enabledSkills.length > 0) {
        const skillPrefix = enabledSkills
          .map((s) => `[Skill: ${s.name}]\n${s.content}`)
          .join('\n\n');
        messageText = `${skillPrefix}\n\n---\n\n${text}`;
      }

      const gen = streamChat(baseUrl, { Message: messageText, SessionId: sessionId }, controller.signal);
'@ @'
      const promptStore = usePromptManagementStore.getState();
      const binding = promptStore.bindings[sessionId];
      const profileId = binding?.profileId || promptStore.selectedProfileId || 'default';
      const sessionPromptNote = binding?.sessionPromptNote ?? '';

      const gen = streamChat(
        baseUrl,
        {
          Message: text,
          SessionId: sessionId,
          ProfileId: profileId,
          SessionPromptNote: sessionPromptNote,
        },
        controller.signal
      );
'@ 'chat send message'
$chatContent = Replace-ExactText $chatContent @'
      const [history, recovery] = await Promise.all([
        fetchSessionHistory(sessionId),
        fetchRecoveryInfo(sessionId),
      ]);
'@ @'
      const [history, recovery] = await Promise.all([
        fetchSessionHistory(sessionId),
        fetchRecoveryInfo(sessionId),
        usePromptManagementStore.getState().loadBinding(sessionId),
      ]);
'@ 'chat switch session'
Write-Utf8NoBom $chatPath $chatContent

$sidebarPath = 'src/components/layout/Sidebar.tsx'
Backup-CurrentFile $sidebarPath
$sidebarContent = Get-HeadText $sidebarPath
$sidebarContent = Replace-ExactText $sidebarContent @'
  key: WorkspaceView | 'skills' | 'settings';
'@ @'
  key: WorkspaceView | 'skills' | 'prompt-studio' | 'settings';
'@ 'sidebar nav type'
$sidebarContent = Replace-ExactText $sidebarContent @'
  {
    key: 'settings',
'@ @'
  {
    key: 'prompt-studio',
    label: 'Prompt Studio',
    icon: (
      <svg width="18" height="18" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="1.9" strokeLinecap="round" strokeLinejoin="round">
        <path d="M4 7h16" />
        <path d="M4 12h16" />
        <path d="M4 17h16" />
        <circle cx="9" cy="7" r="2" fill="currentColor" stroke="none" />
        <circle cx="15" cy="12" r="2" fill="currentColor" stroke="none" />
        <circle cx="11" cy="17" r="2" fill="currentColor" stroke="none" />
      </svg>
    ),
  },
  {
    key: 'settings',
'@ 'sidebar prompt entry'
$sidebarContent = Replace-ExactText $sidebarContent @'
          const isAction = item.key === 'skills' || item.key === 'settings';
'@ @'
          const isAction = item.key === 'skills' || item.key === 'prompt-studio' || item.key === 'settings';
'@ 'sidebar action detection'
$sidebarContent = Replace-ExactText $sidebarContent @'
            if (item.key === 'settings') {
              openDrawer('settings');
              return;
            }
'@ @'
            if (item.key === 'prompt-studio') {
              openDrawer('prompt-studio');
              return;
            }
            if (item.key === 'settings') {
              openDrawer('settings');
              return;
            }
'@ 'sidebar prompt branch'
Write-Utf8NoBom $sidebarPath $sidebarContent

$rightPanelPath = 'src/components/layout/RightPanel.tsx'
Backup-CurrentFile $rightPanelPath
$rightPanelContent = Get-HeadText $rightPanelPath
$rightPanelContent = Replace-RegexText $rightPanelContent @'
<button className="right-header__link" type="button" onClick=\{\(\) => openDrawer\('skill-store'\)\}>\s*.*?\s*</button>
'@ @'
<button className="right-header__link" type="button" onClick={() => openDrawer('prompt-studio')}>
          Prompt Studio
        </button>
'@ 'right panel prompt studio link'
Write-Utf8NoBom $rightPanelPath $rightPanelContent

$promptDrawerPath = 'src/components/workspace/PromptStudioDrawer.tsx'
$promptDrawerContent = @'
import { useEffect, useState, type CSSProperties } from 'react';
import type { PromptProfile } from '../../api/types';
import { useChatStore } from '../../stores/chat';
import { usePromptManagementStore } from '../../stores/promptManagement';
import { useWorkspaceStore } from '../../stores/workspace';

function createBlankProfile(id = `profile-${Date.now().toString(36)}`): PromptProfile {
  return {
    id,
    name: 'New Profile',
    description: '',
    basePromptOverride: '',
    enabledPromptModules: [],
    disabledPromptModules: [],
    enabledSkills: [],
    disabledSkills: [],
    toolExposureOverrides: {},
    mcpServerOverrides: {},
    moduleOrder: [],
    notes: '',
    updatedAt: Date.now(),
  };
}

function slugify(value: string): string {
  return value
    .trim()
    .toLowerCase()
    .replace(/[^a-z0-9]+/g, '-')
    .replace(/^-+|-+$/g, '');
}

function parseList(value: string): string[] {
  return value
    .split(/[\r\n,]+/)
    .map((item) => item.trim())
    .filter(Boolean);
}

function formatList(values: string[]): string {
  return values.join('\n');
}

function parseToolExposureOverrides(value: string): Record<string, string> {
  const result: Record<string, string> = {};
  for (const line of value.split(/[\r\n]+/)) {
    const trimmed = line.trim();
    if (!trimmed) continue;

    const separatorIndex = trimmed.indexOf('=');
    if (separatorIndex <= 0) continue;

    const key = trimmed.slice(0, separatorIndex).trim();
    const mode = trimmed.slice(separatorIndex + 1).trim().toLowerCase();
    if (!key || !['direct', 'ondemand', 'hidden'].includes(mode)) continue;

    result[key] = mode;
  }

  return result;
}

function formatToolExposureOverrides(values: Record<string, string>): string {
  return Object.entries(values)
    .sort(([left], [right]) => left.localeCompare(right))
    .map(([key, value]) => `${key}=${value}`)
    .join('\n');
}

function normalizeDraft(profile: PromptProfile): PromptProfile {
  const id = profile.id.trim() || slugify(profile.name) || `profile-${Date.now().toString(36)}`;
  const name = profile.name.trim() || id;

  return {
    ...profile,
    id,
    name,
    description: profile.description.trim(),
    basePromptOverride: profile.basePromptOverride?.trim() || null,
    enabledPromptModules: Array.from(new Set(profile.enabledPromptModules)),
    disabledPromptModules: Array.from(new Set(profile.disabledPromptModules)),
    enabledSkills: Array.from(new Set(profile.enabledSkills)),
    disabledSkills: Array.from(new Set(profile.disabledSkills)),
    toolExposureOverrides: profile.toolExposureOverrides,
    notes: profile.notes.trim(),
    updatedAt: Date.now(),
  };
}

function sectionCardStyle(): CSSProperties {
  return {
    border: '1px solid var(--border-light)',
    borderRadius: 18,
    padding: 16,
    background: 'var(--panel-muted)',
  };
}

export default function PromptStudioDrawer() {
  const closeDrawer = useWorkspaceStore((state) => state.closeDrawer);
  const currentSessionId = useChatStore((state) => state.currentSessionId);

  const catalog = usePromptManagementStore((state) => state.catalog);
  const profiles = usePromptManagementStore((state) => state.profiles);
  const preview = usePromptManagementStore((state) => state.preview);
  const bindings = usePromptManagementStore((state) => state.bindings);
  const selectedProfileId = usePromptManagementStore((state) => state.selectedProfileId);
  const loading = usePromptManagementStore((state) => state.loading);
  const loadCatalog = usePromptManagementStore((state) => state.loadCatalog);
  const loadProfiles = usePromptManagementStore((state) => state.loadProfiles);
  const selectProfile = usePromptManagementStore((state) => state.selectProfile);
  const saveProfile = usePromptManagementStore((state) => state.saveProfile);
  const removeProfile = usePromptManagementStore((state) => state.removeProfile);
  const loadBinding = usePromptManagementStore((state) => state.loadBinding);
  const bindSession = usePromptManagementStore((state) => state.bindSession);
  const previewProfile = usePromptManagementStore((state) => state.previewProfile);
  const reloadAssets = usePromptManagementStore((state) => state.reloadAssets);

  const [draft, setDraft] = useState<PromptProfile>(() => createBlankProfile());
  const [sessionPromptNote, setSessionPromptNote] = useState('');
  const [previewMessage, setPreviewMessage] = useState('Summarize the capabilities exposed by this profile.');
  const [statusText, setStatusText] = useState('');
  const [errorText, setErrorText] = useState('');

  const currentBinding = currentSessionId ? bindings[currentSessionId] : undefined;
  const selectedProfile = profiles.find((profile) => profile.id === selectedProfileId) ?? null;

  useEffect(() => {
    void Promise.all([loadCatalog(), loadProfiles()]).catch((error) => {
      setErrorText(error instanceof Error ? error.message : String(error));
    });
  }, [loadCatalog, loadProfiles]);

  useEffect(() => {
    if (!currentSessionId) return;
    void loadBinding(currentSessionId).catch(() => {});
  }, [currentSessionId, loadBinding]);

  useEffect(() => {
    if (selectedProfile) {
      setDraft(selectedProfile);
    } else if (profiles.length > 0 && !draft.id) {
      setDraft(profiles[0]);
    }
  }, [draft.id, profiles, selectedProfile]);

  useEffect(() => {
    setSessionPromptNote(currentBinding?.sessionPromptNote ?? '');
  }, [currentBinding?.sessionPromptNote]);

  const updateDraft = (patch: Partial<PromptProfile>) => {
    setDraft((current) => ({ ...current, ...patch }));
  };

  const handleCreateDraft = () => {
    const next = createBlankProfile();
    setDraft(next);
    setStatusText('');
    setErrorText('');
  };

  const persistDraft = async () => {
    const saved = await saveProfile(normalizeDraft(draft));
    setDraft(saved);
    selectProfile(saved.id);
    setStatusText(`Saved profile ${saved.name}.`);
    setErrorText('');
    return saved;
  };

  const handleSave = async () => {
    try {
      await persistDraft();
    } catch (error) {
      setErrorText(error instanceof Error ? error.message : String(error));
    }
  };

  const handlePreview = async () => {
    try {
      const saved = await persistDraft();
      await previewProfile(saved.id, {
        message: previewMessage,
        sessionPromptNote,
      });
      setStatusText(`Preview refreshed for ${saved.name}.`);
    } catch (error) {
      setErrorText(error instanceof Error ? error.message : String(error));
    }
  };

  const handleBindSession = async () => {
    if (!currentSessionId) {
      setErrorText('Create or open a session before binding a prompt profile.');
      return;
    }

    try {
      const saved = await persistDraft();
      await bindSession(currentSessionId, saved.id, sessionPromptNote);
      setStatusText(`Bound ${saved.name} to session ${currentSessionId}.`);
    } catch (error) {
      setErrorText(error instanceof Error ? error.message : String(error));
    }
  };

  const handleDelete = async () => {
    if (draft.id === 'default') {
      setErrorText('The default profile cannot be deleted.');
      return;
    }

    if (!profiles.some((profile) => profile.id === draft.id)) {
      setDraft(createBlankProfile());
      return;
    }

    if (!window.confirm(`Delete profile ${draft.name}?`)) {
      return;
    }

    try {
      await removeProfile(draft.id);
      setDraft(profiles.find((profile) => profile.id !== draft.id) ?? createBlankProfile());
      setStatusText(`Deleted profile ${draft.name}.`);
      setErrorText('');
    } catch (error) {
      setErrorText(error instanceof Error ? error.message : String(error));
    }
  };

  const handleReload = async () => {
    try {
      await reloadAssets();
      setStatusText('Prompt catalog reloaded.');
      setErrorText('');
    } catch (error) {
      setErrorText(error instanceof Error ? error.message : String(error));
    }
  };

  return (
    <div className="workspace-overlay is-open" onClick={(event) => event.target === event.currentTarget && closeDrawer()}>
      <div className="workspace-drawer workspace-drawer--wide" style={{ maxWidth: 1400 }}>
        <div className="workspace-modal__header">
          <div>
            <div className="workspace-modal__title">Prompt Studio</div>
            <div className="workspace-modal__meta">Manage prompt profiles, preview the final system prompt, and bind a profile to the active session.</div>
          </div>
          <button className="workspace-close-button" type="button" onClick={closeDrawer}>
            x
          </button>
        </div>

        <div className="workspace-drawer__body" style={{ display: 'grid', gridTemplateColumns: '280px minmax(0, 1fr)', gap: 18 }}>
          <div style={{ display: 'grid', gap: 14, alignContent: 'start' }}>
            <div style={sectionCardStyle()}>
              <div className="workspace-subtitle" style={{ marginTop: 0 }}>Profiles</div>
              <div style={{ display: 'grid', gap: 8, maxHeight: 360, overflow: 'auto' }}>
                {profiles.map((profile) => (
                  <button
                    key={profile.id}
                    type="button"
                    className={`workspace-selector-row ${draft.id === profile.id ? 'is-selected' : ''}`}
                    onClick={() => {
                      selectProfile(profile.id);
                      setDraft(profile);
                    }}
                  >
                    <div style={{ minWidth: 0, textAlign: 'left' }}>
                      <div className="workspace-selector-row__title">{profile.name}</div>
                      <div className="workspace-selector-row__meta">{profile.id}</div>
                    </div>
                  </button>
                ))}
              </div>

              <div style={{ display: 'flex', gap: 8, marginTop: 12 }}>
                <button className="workspace-secondary-button" type="button" onClick={handleCreateDraft}>
                  New Profile
                </button>
                <button className="workspace-secondary-button" type="button" onClick={handleReload}>
                  Reload Assets
                </button>
              </div>
            </div>

            <div style={sectionCardStyle()}>
              <div className="workspace-subtitle" style={{ marginTop: 0 }}>Session Binding</div>
              <div className="workspace-selector-row__meta">
                {currentSessionId ? `Active session: ${currentSessionId}` : 'No active session yet.'}
              </div>
              <textarea
                value={sessionPromptNote}
                onChange={(event) => setSessionPromptNote(event.target.value)}
                rows={5}
                style={{ width: '100%', marginTop: 12, resize: 'vertical', borderRadius: 14, border: '1px solid var(--border-light)', padding: 12, background: 'var(--surface-1)' }}
                placeholder="Add session-specific guidance that should be appended to the base prompt."
              />
              {currentBinding && (
                <div className="workspace-selector-row__meta" style={{ marginTop: 10 }}>
                  Bound profile: {currentBinding.profileId || 'default'}
                </div>
              )}
            </div>

            {statusText && (
              <div style={{ ...sectionCardStyle(), color: 'var(--success)' }}>
                {statusText}
              </div>
            )}
            {errorText && (
              <div style={{ ...sectionCardStyle(), color: 'var(--danger)' }}>
                {errorText}
              </div>
            )}
          </div>

          <div style={{ display: 'grid', gap: 16 }}>
            <div style={sectionCardStyle()}>
              <div className="workspace-field-grid" style={{ gridTemplateColumns: '1fr 1fr' }}>
                <label className="workspace-field">
                  <span>Profile ID</span>
                  <input
                    value={draft.id}
                    onChange={(event) => updateDraft({ id: event.target.value })}
                    style={{ borderRadius: 14, border: '1px solid var(--border-light)', padding: '12px 14px', background: 'var(--surface-1)' }}
                  />
                </label>

                <label className="workspace-field">
                  <span>Profile Name</span>
                  <input
                    value={draft.name}
                    onChange={(event) => updateDraft({ name: event.target.value })}
                    style={{ borderRadius: 14, border: '1px solid var(--border-light)', padding: '12px 14px', background: 'var(--surface-1)' }}
                  />
                </label>
              </div>

              <label className="workspace-field" style={{ marginTop: 14 }}>
                <span>Description</span>
                <textarea
                  value={draft.description}
                  onChange={(event) => updateDraft({ description: event.target.value })}
                  rows={3}
                  style={{ width: '100%', resize: 'vertical', borderRadius: 14, border: '1px solid var(--border-light)', padding: 12, background: 'var(--surface-1)' }}
                />
              </label>

              <label className="workspace-field" style={{ marginTop: 14 }}>
                <span>Base Prompt Override</span>
                <textarea
                  value={draft.basePromptOverride ?? ''}
                  onChange={(event) => updateDraft({ basePromptOverride: event.target.value })}
                  rows={6}
                  style={{ width: '100%', resize: 'vertical', borderRadius: 14, border: '1px solid var(--border-light)', padding: 12, background: 'var(--surface-1)' }}
                />
              </label>

              <div className="workspace-field-grid" style={{ gridTemplateColumns: '1fr 1fr', marginTop: 14 }}>
                <label className="workspace-field">
                  <span>Enabled Prompt Modules</span>
                  <textarea
                    value={formatList(draft.enabledPromptModules)}
                    onChange={(event) => updateDraft({ enabledPromptModules: parseList(event.target.value) })}
                    rows={6}
                    style={{ width: '100%', resize: 'vertical', borderRadius: 14, border: '1px solid var(--border-light)', padding: 12, background: 'var(--surface-1)' }}
                    placeholder="One module per line"
                  />
                </label>

                <label className="workspace-field">
                  <span>Disabled Prompt Modules</span>
                  <textarea
                    value={formatList(draft.disabledPromptModules)}
                    onChange={(event) => updateDraft({ disabledPromptModules: parseList(event.target.value) })}
                    rows={6}
                    style={{ width: '100%', resize: 'vertical', borderRadius: 14, border: '1px solid var(--border-light)', padding: 12, background: 'var(--surface-1)' }}
                    placeholder="One module per line"
                  />
                </label>
              </div>

              <div className="workspace-field-grid" style={{ gridTemplateColumns: '1fr 1fr', marginTop: 14 }}>
                <label className="workspace-field">
                  <span>Enabled Skills</span>
                  <textarea
                    value={formatList(draft.enabledSkills)}
                    onChange={(event) => updateDraft({ enabledSkills: parseList(event.target.value) })}
                    rows={6}
                    style={{ width: '100%', resize: 'vertical', borderRadius: 14, border: '1px solid var(--border-light)', padding: 12, background: 'var(--surface-1)' }}
                    placeholder="One skill per line"
                  />
                </label>

                <label className="workspace-field">
                  <span>Disabled Skills</span>
                  <textarea
                    value={formatList(draft.disabledSkills)}
                    onChange={(event) => updateDraft({ disabledSkills: parseList(event.target.value) })}
                    rows={6}
                    style={{ width: '100%', resize: 'vertical', borderRadius: 14, border: '1px solid var(--border-light)', padding: 12, background: 'var(--surface-1)' }}
                    placeholder="One skill per line"
                  />
                </label>
              </div>

              <div className="workspace-field-grid" style={{ gridTemplateColumns: '1fr 1fr', marginTop: 14 }}>
                <label className="workspace-field">
                  <span>Module Order</span>
                  <textarea
                    value={formatList(draft.moduleOrder)}
                    onChange={(event) => updateDraft({ moduleOrder: parseList(event.target.value) })}
                    rows={5}
                    style={{ width: '100%', resize: 'vertical', borderRadius: 14, border: '1px solid var(--border-light)', padding: 12, background: 'var(--surface-1)' }}
                    placeholder="One module per line"
                  />
                </label>

                <label className="workspace-field">
                  <span>Tool Exposure Overrides</span>
                  <textarea
                    value={formatToolExposureOverrides(draft.toolExposureOverrides)}
                    onChange={(event) => updateDraft({ toolExposureOverrides: parseToolExposureOverrides(event.target.value) })}
                    rows={5}
                    style={{ width: '100%', resize: 'vertical', borderRadius: 14, border: '1px solid var(--border-light)', padding: 12, background: 'var(--surface-1)' }}
                    placeholder="tool_name=direct"
                  />
                </label>
              </div>

              <label className="workspace-field" style={{ marginTop: 14 }}>
                <span>Notes</span>
                <textarea
                  value={draft.notes}
                  onChange={(event) => updateDraft({ notes: event.target.value })}
                  rows={4}
                  style={{ width: '100%', resize: 'vertical', borderRadius: 14, border: '1px solid var(--border-light)', padding: 12, background: 'var(--surface-1)' }}
                />
              </label>

              <div style={{ display: 'flex', gap: 10, flexWrap: 'wrap', marginTop: 16 }}>
                <button className="workspace-primary-button" type="button" onClick={handleSave} disabled={loading}>
                  Save Profile
                </button>
                <button className="workspace-secondary-button" type="button" onClick={handlePreview} disabled={loading}>
                  Save & Preview
                </button>
                <button className="workspace-secondary-button" type="button" onClick={handleBindSession} disabled={loading}>
                  Bind Active Session
                </button>
                <button className="workspace-secondary-button" type="button" onClick={handleDelete} disabled={loading || draft.id === 'default'}>
                  Delete
                </button>
              </div>
            </div>

            <div style={sectionCardStyle()}>
              <div className="workspace-subtitle" style={{ marginTop: 0 }}>Preview Request Message</div>
              <textarea
                value={previewMessage}
                onChange={(event) => setPreviewMessage(event.target.value)}
                rows={3}
                style={{ width: '100%', resize: 'vertical', borderRadius: 14, border: '1px solid var(--border-light)', padding: 12, background: 'var(--surface-1)' }}
              />
            </div>

            <div style={{ ...sectionCardStyle(), display: 'grid', gap: 12 }}>
              <div className="workspace-subtitle" style={{ marginTop: 0 }}>Final System Prompt Preview</div>
              {preview ? (
                <>
                  <div className="workspace-selector-row__meta">
                    Active modules: {preview.activeModules.join(', ') || 'none'}
                  </div>
                  <div className="workspace-selector-row__meta">
                    Active skills: {preview.activeSkills.join(', ') || 'none'}
                  </div>
                  <div className="workspace-selector-row__meta">
                    Active tools: {preview.activeTools.join(', ') || 'none'}
                  </div>
                  <div className="workspace-selector-row__meta">
                    Budget: {preview.budgetReport.totalTokens} tokens
                  </div>
                  <pre style={{ margin: 0, whiteSpace: 'pre-wrap', overflow: 'auto', maxHeight: 360, borderRadius: 14, border: '1px solid var(--border-light)', padding: 14, background: 'var(--surface-1)' }}>
                    {preview.finalSystemPrompt}
                  </pre>
                </>
              ) : (
                <div className="workspace-selector-row__meta">Save a profile and preview it to inspect the assembled system prompt.</div>
              )}
            </div>

            <div style={sectionCardStyle()}>
              <div className="workspace-subtitle" style={{ marginTop: 0 }}>Catalog Snapshot</div>
              <div className="workspace-selector-row__meta" style={{ marginBottom: 8 }}>
                Prompt modules: {catalog?.promptModules.map((item) => item.name).join(', ') || 'loading'}
              </div>
              <div className="workspace-selector-row__meta" style={{ marginBottom: 8 }}>
                Skills: {catalog?.skills.map((item) => item.name).join(', ') || 'loading'}
              </div>
              <div className="workspace-selector-row__meta">
                Tools: {catalog?.tools.map((item) => item.name).join(', ') || 'loading'}
              </div>
            </div>
          </div>
        </div>
      </div>
    </div>
  );
}
'@
Write-Utf8NoBom $promptDrawerPath $promptDrawerContent

$overlaysPath = 'src/components/workspace/WorkspaceOverlays.tsx'
Backup-CurrentFile $overlaysPath
$overlaysContent = Get-HeadText $overlaysPath
$overlaysContent = Replace-ExactText $overlaysContent @'
import { useWorkspaceStore } from '../../stores/workspace';
import { useChatStore } from '../../stores/chat';
import { searchSkills, getCategories, getSkillDetail, type LMSkillItem, type LMCategory } from '../../api/skillStore';
import { useSkillStore } from '../../stores/skill';
'@ @'
import { useWorkspaceStore } from '../../stores/workspace';
import { useChatStore } from '../../stores/chat';
import { usePromptManagementStore } from '../../stores/promptManagement';
import { searchSkills, getCategories, getSkillDetail, type LMSkillItem, type LMCategory } from '../../api/skillStore';
import { useSkillStore } from '../../stores/skill';
import PromptStudioDrawer from './PromptStudioDrawer';
'@ 'overlays imports'
$overlaysContent = Replace-ExactText $overlaysContent @'
  const clearComposerText = useWorkspaceStore((s) => s.clearComposerText);
  const newSession = useChatStore((s) => s.newSession);

  const modeCards = [
'@ @'
  const clearComposerText = useWorkspaceStore((s) => s.clearComposerText);
  const newSession = useChatStore((s) => s.newSession);
  const promptProfiles = usePromptManagementStore((s) => s.profiles);
  const selectedPromptProfileId = usePromptManagementStore((s) => s.selectedProfileId);
  const loadPromptProfiles = usePromptManagementStore((s) => s.loadProfiles);
  const selectPromptProfile = usePromptManagementStore((s) => s.selectProfile);
  const bindPromptSession = usePromptManagementStore((s) => s.bindSession);
  const [sessionPromptNote, setSessionPromptNote] = useState('');

  useEffect(() => {
    if (promptProfiles.length === 0) {
      void loadPromptProfiles().catch(() => {});
    }
  }, [loadPromptProfiles, promptProfiles.length]);

  const modeCards = [
'@ 'new chat prompt hooks'
$overlaysContent = Replace-ExactText $overlaysContent @'
          <div className="workspace-modal-list">
            {knowledgeBases.map((item) => (
              <button
                key={item.id}
                type="button"
                className={`workspace-selector-row ${item.selected ? 'is-selected' : ''}`}
                onClick={() => toggleKnowledgeSelection(item.id)}
              >
                <div>
                  <div className="workspace-selector-row__title">{item.title}</div>
                  <div className="workspace-selector-row__meta">{item.description}</div>
                </div>
                <div className="workspace-selector-row__check">
                  <svg width="12" height="12" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="2.2" strokeLinecap="round" strokeLinejoin="round">
                    <path d="m5 12 4 4L19 6" />
                  </svg>
                </div>
              </button>
            ))}
          </div>
        </div>
'@ @'
          <div className="workspace-modal-list">
            {knowledgeBases.map((item) => (
              <button
                key={item.id}
                type="button"
                className={`workspace-selector-row ${item.selected ? 'is-selected' : ''}`}
                onClick={() => toggleKnowledgeSelection(item.id)}
              >
                <div>
                  <div className="workspace-selector-row__title">{item.title}</div>
                  <div className="workspace-selector-row__meta">{item.description}</div>
                </div>
                <div className="workspace-selector-row__check">
                  <svg width="12" height="12" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="2.2" strokeLinecap="round" strokeLinejoin="round">
                    <path d="m5 12 4 4L19 6" />
                  </svg>
                </div>
              </button>
            ))}
          </div>

          <div className="workspace-subtitle">Prompt Profile</div>
          <div className="workspace-field-grid">
            <label className="workspace-field">
              <span>Prompt Profile</span>
              <select
                value={selectedPromptProfileId}
                onChange={(event) => selectPromptProfile(event.target.value)}
              >
                {promptProfiles.length === 0 ? (
                  <option value="">Loading profiles...</option>
                ) : (
                  promptProfiles.map((profile) => (
                    <option key={profile.id} value={profile.id}>
                      {profile.name}
                    </option>
                  ))
                )}
              </select>
            </label>

            <label className="workspace-field">
              <span>Session Prompt Note</span>
              <textarea
                value={sessionPromptNote}
                onChange={(event) => setSessionPromptNote(event.target.value)}
                rows={4}
                style={{ minHeight: 112, resize: 'vertical' }}
                placeholder="Add session-specific guidance for this conversation."
              />
            </label>
          </div>
        </div>
'@ 'new chat prompt form'
$overlaysContent = Replace-ExactText $overlaysContent @'
            onClick={() => {
              newSession();
              clearComposerText();
              openView('chat');
              closeModal();
            }}
'@ @'
            onClick={async () => {
              const sessionId = newSession();
              const profileId = selectedPromptProfileId || promptProfiles[0]?.id;
              try {
                if (profileId) {
                  await bindPromptSession(sessionId, profileId, sessionPromptNote);
                }
              } catch {
                // Ignore binding failures here so the user can still enter the new session.
              }
              clearComposerText();
              openView('chat');
              closeModal();
            }}
'@ 'new chat create action'
$overlaysContent = Replace-ExactText $overlaysContent @'
      {activeModal === 'new-chat' && <NewChatModal />}
      {activeModal === 'export' && <ExportModal />}
      {activeModal === 'skill-detail' && <SkillDetailModal />}
      {activeDrawer === 'settings' && <SettingsDrawer />}
      {activeDrawer === 'skill-store' && <SkillStoreDrawer />}
'@ @'
      {activeModal === 'new-chat' && <NewChatModal />}
      {activeModal === 'export' && <ExportModal />}
      {activeModal === 'skill-detail' && <SkillDetailModal />}
      {activeDrawer === 'settings' && <SettingsDrawer />}
      {activeDrawer === 'skill-store' && <SkillStoreDrawer />}
      {activeDrawer === 'prompt-studio' && <PromptStudioDrawer />}
'@ 'workspace overlays prompt drawer'
Write-Utf8NoBom $overlaysPath $overlaysContent
