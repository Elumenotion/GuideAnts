import ChatMarkdownViewer from './ChatMarkdownViewer';
import UserAvatar from '../../common/UserAvatar';
import { ConfirmationDialog } from '../../common/ConfirmationDialog';
import { FaUndoAlt, FaExpandAlt, FaCut, FaCodeBranch } from 'react-icons/fa';
import { useState } from 'react';
import { AttachedFile } from '../../../types/conversation';

interface UserCellProps {
  content: string;
  isLast: boolean;
  onUndo?: () => void;
  /** Removes this message's turn and everything after it (confirmation-gated). */
  onPrune?: () => void;
  /** Creates a truncated fork of the conversation (confirmation-gated, user-named). */
  onFork?: (name: string) => void;
  /** Existing conversation title; default fork name is "[title] (Fork)". */
  conversationTitle?: string;
  /** Disable Prune (streaming / locked / busy). Fork is gated separately:
   *  it only clones history, so it stays available while the source streams. */
  actionsDisabled?: boolean;
  /** Disable Fork (a fork is already in flight). */
  forkDisabled?: boolean;
  userId?: string;
  userName?: string;
  userEmail?: string;
  attachments?: AttachedFile[];
  onPreviewFile?: (fileId: string) => void;
  onPreviewFileByPath?: (relativePath: string) => void;
  projectId?: string;
  notebookId?: string;
}

/**
 * UserCell displays a read-only user message in cell-based layout.
 * Shows undo button on the last user cell if provided.
 * Displays user avatar with initials instead of generic "U".
 */
export default function UserCell({
  content,
  isLast,
  onUndo,
  onPrune,
  onFork,
  conversationTitle,
  actionsDisabled = false,
  forkDisabled = false,
  userId,
  userName,
  userEmail,
  attachments,
  onPreviewFile,
  onPreviewFileByPath,
  projectId,
  notebookId,
}: UserCellProps) {
  const [isFull, setIsFull] = useState(false);
  const [showUndoConfirm, setShowUndoConfirm] = useState(false);
  const [showPruneConfirm, setShowPruneConfirm] = useState(false);
  const [showForkConfirm, setShowForkConfirm] = useState(false);
  const [forkName, setForkName] = useState('');

  const handleUndoClick = () => {
    setShowUndoConfirm(true);
  };

  const handleUndoConfirm = () => {
    setShowUndoConfirm(false);
    if (onUndo) {
      onUndo();
    }
  };

  const handleUndoCancel = () => {
    setShowUndoConfirm(false);
  };

  const handlePruneConfirm = () => {
    setShowPruneConfirm(false);
    if (onPrune) {
      onPrune();
    }
  };

  const openForkConfirm = () => {
    setForkName(conversationTitle ? `${conversationTitle} (Fork)` : '(Fork)');
    setShowForkConfirm(true);
  };

  const handleForkConfirm = () => {
    const name = forkName.trim();
    if (!name || !onFork) return;
    setShowForkConfirm(false);
    onFork(name);
  };

  if (isFull) {
    return (
      <div className="fixed inset-0 z-50 bg-white overflow-auto select-text">
        {/* Header with controls */}
        <div className="absolute top-4 right-4 flex items-center space-x-2 z-10">
          <button
            onClick={() => setIsFull(false)}
            className="p-1 hover:bg-gray-100 rounded text-gray-500 hover:text-gray-700"
            aria-label="Exit full screen"
            title="Exit full screen"
          >
            <svg className="w-4 h-4" fill="none" stroke="currentColor" viewBox="0 0 24 24">
              <path strokeLinecap="round" strokeLinejoin="round" strokeWidth={2} d="M6 18L18 6M6 6l12 12" />
            </svg>
          </button>
        </div>

        {/* Content area */}
        <div className="pt-6 pr-16 pb-4 pl-4">
          <ChatMarkdownViewer
            text={content}
            className="prose prose-sm max-w-none"
            projectId={projectId}
            notebookId={notebookId}
          />
        </div>
      </div>
    );
  }

  return (
    <>
      {/* User avatar in first column */}
      <div className="flex justify-center items-start pt-2 sm:pt-3 md:pt-4">
        <UserAvatar
          userId={userId}
          userName={userName}
          userEmail={userEmail}
          size="sm" // 32px on mobile
          className="sm:!h-10 sm:!w-10 md:!h-12 md:!w-12 lg:!h-14 lg:!w-14" // Restore desktop sizes
        />
      </div>

      {/* Message content spanning into the third column */}
      <div
        className={`col-span-2 relative border rounded-md bg-white p-2 sm:p-3 md:p-4 shadow-sm my-1 sm:my-2 w-full pl-8 sm:pl-10 md:pl-6 lg:pl-6 ${isLast ? 'pr-8 sm:pr-10 md:pr-12 lg:pr-16' : ''}`}
        role="group"
        aria-label="User message"
        data-testid="message"
        data-role="user"
      >
        {/* Content */}
        <div className="min-h-[2rem] mt-2 mb-2">
          <ChatMarkdownViewer
            text={content}
            className="prose prose-sm max-w-none"
            maxImageHeight={450}
            projectId={projectId}
            notebookId={notebookId}
          />
        </div>

        {attachments && attachments.length > 0 && (
          <div className="flex flex-wrap gap-2 mt-2">
            {attachments.map((att) => (
              <button
                key={att.id}
                onClick={() => {
                  if (att.relativePath && onPreviewFileByPath) {
                    onPreviewFileByPath(att.relativePath);
                  } else if (att.notebookFileId) {
                    onPreviewFile?.(att.notebookFileId);
                  }
                }}
                className="flex items-center px-2 py-1 bg-gray-100 hover:bg-gray-200 rounded text-xs cursor-pointer transition-colors"
                title={`Click to preview ${att.fileName}`}
              >
                <span className="mr-1">📎</span>
                <span className="truncate max-w-[120px]" title={att.fileName}>
                  {att.fileName}
                </span>
                {att.fileSize > 0 && (
                  <span className="ml-1 text-gray-500">
                    ({(att.fileSize / 1024).toFixed(0)}KB)
                  </span>
                )}
              </button>
            ))}
          </div>
        )}

        {/* Action buttons - horizontal row matching AssistantCell's layout.
            Exclusive modes are owned by the caller (CellList passes onUndo only on the
            last turn, onPrune only elsewhere). Fork is offered on every user cell,
            including the last one, and is gated only by forkDisabled. Full screen
            and Undo keep their original isLast gating. */}
        <div className="absolute top-1 right-3 flex flex-row items-center space-x-2">
          {onPrune && (
            <button
              type="button"
              onClick={(e) => { e.stopPropagation(); setShowPruneConfirm(true); }}
              className="p-1 hover:bg-gray-100 rounded text-gray-500 hover:text-gray-700 disabled:opacity-50"
              aria-label="Prune from here"
              title="Prune from here"
              disabled={actionsDisabled}
            >
              <FaCut className="w-4 h-4" />
            </button>
          )}

          {onFork && (
            <button
              type="button"
              onClick={(e) => { e.stopPropagation(); openForkConfirm(); }}
              className="p-1 hover:bg-gray-100 rounded text-gray-500 hover:text-gray-700 disabled:opacity-50"
              aria-label="Fork conversation"
              title="Fork conversation"
              disabled={forkDisabled}
            >
              <FaCodeBranch className="w-4 h-4" />
            </button>
          )}

          {isLast && onUndo && (
            <button
              type="button"
              onClick={(e) => { e.stopPropagation(); handleUndoClick(); }}
              className="p-1 hover:bg-gray-100 rounded text-gray-500 hover:text-gray-700"
              aria-label="Undo last turn"
              title="Undo last turn"
            >
              <FaUndoAlt className="w-4 h-4" />
            </button>
          )}

          {isLast && (
            <button
              type="button"
              onClick={(e) => { e.stopPropagation(); setIsFull(true); }}
              className="p-1 hover:bg-gray-100 rounded text-gray-500 hover:text-gray-700"
              aria-label="Full screen"
              title="Full screen"
            >
              <FaExpandAlt className="w-4 h-4" />
            </button>
          )}
        </div>
      </div>

      {/* Undo confirmation dialog */}
      <ConfirmationDialog
        isOpen={showUndoConfirm}
        onClose={handleUndoCancel}
        onConfirm={handleUndoConfirm}
        title="Undo Last Turn"
        message="This will remove your last message and the assistant's response. This action cannot be undone."
        confirmText="Undo"
        cancelText="Cancel"
        confirmButtonClass="bg-red-600 hover:bg-red-700 text-white"
      />

      {/* Prune confirmation dialog */}
      <ConfirmationDialog
        isOpen={showPruneConfirm}
        onClose={() => setShowPruneConfirm(false)}
        onConfirm={handlePruneConfirm}
        title="Prune from Here"
        message="Warning! this cannot be undone. This will remove this message and everything after it. The message will be moved to the draft so you can edit and resubmit it."
        confirmText="Prune"
        cancelText="Cancel"
        confirmButtonClass="bg-red-600 hover:bg-red-700 text-white"
      />

      {/* Fork confirmation dialog (name input) */}
      <ConfirmationDialog
        isOpen={showForkConfirm}
        onClose={() => setShowForkConfirm(false)}
        onConfirm={handleForkConfirm}
        title="Fork Conversation"
        message="This creates a copy of the conversation up to this message. The message will be moved to the draft in the new conversation."
        confirmText="Fork"
        cancelText="Cancel"
        confirmButtonClass="bg-blue-600 hover:bg-blue-700 text-white"
        confirmDisabled={forkName.trim().length === 0}
        body={
          <div className="mt-3 text-left">
            <label htmlFor="fork-conversation-name" className="block text-sm font-medium text-gray-700 mb-1">
              New conversation name
            </label>
            <input
              id="fork-conversation-name"
              type="text"
              value={forkName}
              onChange={(e) => setForkName(e.target.value)}
              className="w-full px-3 py-2 border border-gray-300 rounded-md text-sm focus:outline-none focus:ring-2 focus:ring-blue-500"
              autoFocus
            />
          </div>
        }
      />
    </>
  );
}
