import { inject, Injectable } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { catchError, map, Observable, of, tap, throwError } from 'rxjs';
import { SplitzService } from '../services/splitz.service';
import { ExpenseDetails } from '../splitz.model';

/**
 * The expenses opened on a page, kept until something changes or the page is left. The page that shows
 * app-expense-details provides it: `providers: [ExpenseDetailsStore]`.
 */
@Injectable()
export class ExpenseDetailsStore {
  private readonly splitzService = inject(SplitzService);
  private readonly kept = new Map<number, ExpenseDetails>();

  constructor() {
    this.splitzService.changed$.pipe(takeUntilDestroyed()).subscribe(() => this.kept.clear());
  }

  /** Also a deleted one, if the API has kept it: it has a deletedAt then. */
  get(expenseId: number): Observable<ExpenseDetails> {
    const kept = this.kept.get(expenseId);
    return kept ? of(kept) : this.splitzService.onGetExpenseDetails(expenseId).pipe(
      catchError(error => error?.status === 404 ? this.splitzService.getDeletedExpense(expenseId) : throwError(() => error)),
      map(response => response.data as ExpenseDetails), tap(details => this.kept.set(expenseId, details)));
  }
}
