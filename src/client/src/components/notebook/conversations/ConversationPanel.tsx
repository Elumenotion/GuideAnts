import React from 'react';
import { useConversation } from '../../../contexts/ConversationContext';
import ConversationHeader from './ConversationHeader';
import CellList from './CellList';

interface ConversationPanelProps {
  conversationId: string;
  projectId: string;
  notebookId: string;
  canEdit?: boolean;
  collaboratorCount?: number;
  onNewConversation?: (conversationId: string) => void;
  isRuntimeLoading?: boolean;
  isChatModelMissing?: boolean;
  /** Existing conversation title; defaults the Fork dialog name to "[title] (Fork)". */
  conversationTitle?: string;
  /** Fork handler owned by the page layer (creates the truncated copy, navigates). */
  onFork?: (messageId: string, name: string) => Promise<boolean> | boolean;
  /** A fork is already in flight; only the Fork buttons wait on this. */
  isForking?: boolean;
}

/**
 * ConversationPanel presents a cell-based chat UI for a single conversation.
 * Implements the new cell-based layout with inline editing and draft composition.
 */
export const ConversationPanel: React.FC<ConversationPanelProps> = ({ 
  conversationId: _conversationId,
  canEdit = false,
  onNewConversation,
  isRuntimeLoading = false,
  isChatModelMissing = false,
  conversationTitle,
  onFork,
  isForking = false
}) => {
  return (
    <div className="flex flex-col h-full min-h-0 w-full overflow-hidden relative">
      <ConversationPanelContent canEdit={canEdit} onNewConversation={onNewConversation} isRuntimeLoading={isRuntimeLoading} isChatModelMissing={isChatModelMissing} conversationTitle={conversationTitle} onFork={onFork} isForking={isForking} />
    </div>
  );
};

const ConversationPanelContent: React.FC<{ canEdit: boolean; onNewConversation?: (conversationId: string) => void; isRuntimeLoading?: boolean; isChatModelMissing?: boolean; conversationTitle?: string; onFork?: (messageId: string, name: string) => Promise<boolean> | boolean; isForking?: boolean }> = ({ canEdit, onNewConversation, isRuntimeLoading, isChatModelMissing, conversationTitle, onFork, isForking = false }) => {
  const { 
    messages, 
    isStreaming, 
    isUndoing,
    isPruning,
    streamingMode,
    sendMessage, 
    undoLastTurn,
    pruneFromMessage,
    draftUserContent,
    setDraftUserContent,
    editingAssistantId,
    startEditingAssistant,
    editAssistantMessage,
    selectedAssistant,
    setSelectedAssistant,
    assistants,
    conversationStarters,
    editError,
    isEditLoading,
    streamingError,
    onPreviewFile,
    onPreviewFileByPath,
    contextStatus,
  } = useConversation();

  const sendBlocked = !canEdit || !!isRuntimeLoading || !!isChatModelMissing || !!isUndoing;
  // Undo and assistant/new-conversation controls do not need a chat model or a ready runtime;
  // they are only blocked by lack of edit permission or an undo already in flight.
  const conversationBusy = !canEdit || !!isUndoing;
  // Prune mutates the source conversation, so it waits while the conversation
  // is busy (streaming, an undo or prune in flight, locked, or no edit
  // permission) - the composer is hidden then. Fork only clones history into a
  // new conversation, so it is independent of streaming/locks and waits only
  // on edit permission and another fork already in flight.
  const cellActionsDisabled = !canEdit || isStreaming || !!isUndoing || !!isPruning;
  const forkDisabled = !canEdit || isForking;

  return (
    <div className="flex flex-col h-full min-h-0 w-full overflow-hidden">
      {/* Conversation header */}
      <ConversationHeader onUndo={undoLastTurn} canEdit={!conversationBusy} onNewConversation={onNewConversation} data-tour-id="conversation.header" />

      {isChatModelMissing && (
        <div className="mx-4 mt-3 rounded-md border border-amber-300 bg-amber-50 px-3 py-2 text-sm text-amber-800" data-tour-id="conversation.no-model-warning">
          No chat model is configured. Open <strong>Settings</strong> and set a default chat model before sending messages.
        </div>
      )}

      {streamingError && (
        <div className="mx-4 mt-3 rounded-md border border-red-200 bg-red-50 px-3 py-2 text-sm text-red-700" data-tour-id="conversation.error">
          {streamingError}
        </div>
      )}

      {/* Main conversation content */}
      <CellList
        data-tour-id="conversation.messages"
        messages={messages}
        isStreaming={isStreaming || !!isRuntimeLoading}
        streamingMode={streamingMode}
        draftUserContent={draftUserContent}
        editingAssistantId={editingAssistantId}
        selectedAssistant={selectedAssistant || undefined}
        assistants={assistants}
        conversationStarters={conversationStarters}
        canEdit={!sendBlocked}

        onDraftChange={!sendBlocked ? setDraftUserContent : () => {}}
        onSendMessage={!sendBlocked ? sendMessage : () => {}}
        onEditAssistant={!sendBlocked ? startEditingAssistant : () => {}}
        onSaveAssistant={!sendBlocked ? editAssistantMessage : async () => {}}
        onAssistantSelect={!sendBlocked ? setSelectedAssistant : () => {}}
        onUndo={!conversationBusy ? undoLastTurn : () => {}}
        canUndo={!conversationBusy}
        onPrune={canEdit ? (messageId) => { void pruneFromMessage(messageId); } : undefined}
        onFork={onFork ? (messageId, name) => { void onFork(messageId, name); } : undefined}
        conversationTitle={conversationTitle}
        cellActionsDisabled={cellActionsDisabled}
        forkDisabled={forkDisabled}
        editError={editError}
        isEditLoading={isEditLoading}
        turnBasedMode={true}
        onPreviewFile={onPreviewFile}
        onPreviewFileByPath={onPreviewFileByPath}
        compactionBoundaryTurnIndex={contextStatus?.boundaryTurnIndex ?? null}
      />
    </div>
  );
}; 



