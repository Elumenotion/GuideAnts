interface CrewMemberTurnContextToggleProps {
  assistantId: string;
  value: boolean;
  onChange: (value: boolean) => void;
  onDirtyChange?: () => void;
}

export function CrewMemberTurnContextToggle({
  assistantId,
  value,
  onChange,
  onDirtyChange,
}: CrewMemberTurnContextToggleProps) {
  return (
    <div className="mt-2">
      <label
        htmlFor={`crew-member-exclude-turn-tools-${assistantId}`}
        className="flex items-start gap-2"
      >
        <input
          id={`crew-member-exclude-turn-tools-${assistantId}`}
          type="checkbox"
          className="mt-0.5 h-4 w-4 rounded border-gray-300 text-blue-600 focus:ring-blue-500"
          checked={value}
          onChange={(e) => {
            onChange(e.target.checked);
            onDirtyChange?.();
          }}
        />
        <span className="text-sm text-gray-700">Exclude Current Turn Tools when Calling</span>
      </label>
      <p className="text-xs text-gray-500 mt-1 pl-6">
        Send this member only your instructions, without the tool calls and results from earlier in
        this turn. Use for members that work from a self-contained brief, or when a long
        turn&apos;s tool output would crowd out their own context. Their own files and context
        options are still sent.
      </p>
    </div>
  );
}
