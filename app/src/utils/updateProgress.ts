export interface UpdateAttempt {
  startedAt: number;
  beforeBuiltAt: string;
  targetBuiltAt: string;
}

export function hasUpdatedBuild(attempt: UpdateAttempt, builtAt?: string): boolean {
  const current = Date.parse(builtAt || '');
  const before = Date.parse(attempt.beforeBuiltAt);
  const target = Date.parse(attempt.targetBuiltAt);
  return Number.isFinite(current) && Number.isFinite(before) && Number.isFinite(target)
    && current > before && current >= target;
}
