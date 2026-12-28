import { SplitzService } from '../services/splitz.service';
import { apiErrorMessage } from '../utils/api-error.util';
import { IdempotencyKeys } from '../utils/idempotency.util';

export function showRestored(splitzService: SplitzService, restored: boolean): void {
  if (restored) splitzService.show('Expense restored', 'success');
  else splitzService.show('The expense was already restored', 'info');
}

/** For Undo in the toast after deleting an expense: the page that deleted it may be gone when it is pressed. */
export function undoDelete(splitzService: SplitzService, expenseId: number): () => void {
  const user = splitzService.getUserId();
  const request = new IdempotencyKeys().addTo({}); // one key for this undo, however often it is tried
  const run = () => {
    if (splitzService.getUserId() !== user) return;
    splitzService.restoreExpense(expenseId, request).subscribe({
      next: ({ restored }) => showRestored(splitzService, restored),
      error: error => {
        if (splitzService.getUserId() !== user) return;
        if (error?.status >= 400 && error.status < 500) return splitzService.show(apiErrorMessage(error, "The expense wasn't restored."), 'error');
        splitzService.show("Undo wasn't confirmed. Check your connection.", 'error', undefined, { label: 'Try again', run });
      }
    });
  };
  return run;
}
