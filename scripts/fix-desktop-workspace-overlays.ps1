$desktopRoot = 'D:\Job\self\Yubo.AI.Claw.Desktop'
$relativePath = 'src/components/workspace/WorkspaceOverlays.tsx'
$targetPath = Join-Path $desktopRoot $relativePath
$backupRoot = 'D:\Job\self\Yubo.AI.Claw\desktop-repair-backup'
$backupPath = Join-Path $backupRoot $relativePath
$tempHeadPath = Join-Path 'D:\Job\self\Yubo.AI.Claw\tmp' 'WorkspaceOverlays.head.tsx'
$utf8NoBom = New-Object System.Text.UTF8Encoding($false)

function Ensure-Directory([string]$path) {
    if (-not (Test-Path $path)) {
        New-Item -ItemType Directory -Path $path -Force | Out-Null
    }
}

function Replace-Exact([string]$content, [string]$oldValue, [string]$newValue, [string]$label) {
    $normalizedContent = $content.Replace("`r`n", "`n")
    $normalizedOldValue = $oldValue.Replace("`r`n", "`n")
    $normalizedNewValue = $newValue.Replace("`r`n", "`n")

    if (-not $normalizedContent.Contains($normalizedOldValue)) {
        throw "Expected snippet was not found for $label"
    }

    return $normalizedContent.Replace($normalizedOldValue, $normalizedNewValue)
}

Ensure-Directory (Split-Path -Parent $backupPath)
Ensure-Directory (Split-Path -Parent $tempHeadPath)

Copy-Item -LiteralPath $targetPath -Destination $backupPath -Force

$gitShowCommand = "chcp 65001 >NUL & git -C `"$desktopRoot`" show HEAD:$relativePath > `"$tempHeadPath`""
cmd /c $gitShowCommand

if (-not (Test-Path $tempHeadPath)) {
    throw 'Failed to materialize HEAD version of WorkspaceOverlays.tsx'
}

$content = [System.IO.File]::ReadAllText($tempHeadPath, [System.Text.Encoding]::UTF8)

$content = Replace-Exact $content @"
import { useWorkspaceStore } from '../../stores/workspace';
import { useChatStore } from '../../stores/chat';
import { searchSkills, getCategories, getSkillDetail, type LMSkillItem, type LMCategory } from '../../api/skillStore';
import { useSkillStore } from '../../stores/skill';
"@ @"
import { useWorkspaceStore } from '../../stores/workspace';
import { useChatStore } from '../../stores/chat';
import { usePromptManagementStore } from '../../stores/promptManagement';
import { searchSkills, getCategories, getSkillDetail, type LMSkillItem, type LMCategory } from '../../api/skillStore';
import { useSkillStore } from '../../stores/skill';
import PromptStudioDrawer from './PromptStudioDrawer';
"@ 'imports'

$content = Replace-Exact $content @"
  const clearComposerText = useWorkspaceStore((s) => s.clearComposerText);
  const newSession = useChatStore((s) => s.newSession);

  const modeCards = [
"@ @"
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
"@ 'new chat hooks'

$content = Replace-Exact $content @"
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
"@ @"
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
"@ 'new chat prompt fields'

$content = Replace-Exact $content @"
            onClick={() => {
              newSession();
              clearComposerText();
              openView('chat');
              closeModal();
            }}
"@ @"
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
"@ 'new chat create action'

$content = Replace-Exact $content @"
      {activeModal === 'skill-detail' && <SkillDetailModal />}
      {activeDrawer === 'settings' && <SettingsDrawer />}
      {activeDrawer === 'skill-store' && <SkillStoreDrawer />}
"@ @"
      {activeModal === 'skill-detail' && <SkillDetailModal />}
      {activeDrawer === 'settings' && <SettingsDrawer />}
      {activeDrawer === 'skill-store' && <SkillStoreDrawer />}
      {activeDrawer === 'prompt-studio' && <PromptStudioDrawer />}
"@ 'prompt studio drawer'

[System.IO.File]::WriteAllText($targetPath, $content, $utf8NoBom)
