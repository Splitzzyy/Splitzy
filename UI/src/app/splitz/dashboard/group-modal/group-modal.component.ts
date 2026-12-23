import { Component, ElementRef, EventEmitter, OnDestroy, Output, ViewChild } from '@angular/core';
import { Router } from '@angular/router';
import { Observable, catchError, map, of, switchMap } from 'rxjs';
import { AvatarComponent } from '../../../shared/avatar.component';
import { DialogComponent } from '../../../shared/dialog.component';
import { SplitzService } from '../../services/splitz.service';
import { apiErrorMessage } from '../../utils/api-error.util';
import { IdempotencyKeys } from '../../utils/idempotency.util';

const MAX_EMAILS = 50; // of the API, for one request
const EMAIL = /^[^\s@]+@[^\s@]+\.[^\s@]+$/;
/** Also the characters around an address copied from a mail: "Riya" <riya@example.com> */
const addresses = (text: string) => text.split(/[\s,;<>"]+/).filter(Boolean);

/** Creates a group and opens it. It saves by itself; the parent only removes it on (close). */
@Component({
  selector: 'app-group-modal',
  imports: [AvatarComponent, DialogComponent],
  templateUrl: './group-modal.component.html'
})
export class GroupModalComponent implements OnDestroy {
  @Output() close = new EventEmitter<void>();
  @ViewChild('emailField') private emailField!: ElementRef<HTMLInputElement>;

  readonly userId = localStorage.getItem('userId');
  readonly userName = localStorage.getItem('userName');
  private readonly ownEmail = localStorage.getItem('userEmail') ?? '';

  groupName = '';
  /** Typed, but not on the list yet */
  email = '';
  emailError = '';
  userEmails: string[] = [];
  saving = false;
  error = '';

  private readonly idempotencyKeys = new IdempotencyKeys();
  private destroyed = false;

  constructor(
    private splitzService: SplitzService,
    private router: Router
  ) { }

  ngOnDestroy(): void { this.destroyed = true; }

  /** Puts the addresses of the field on the list. What can't be added stays in the field, with the reason next to it. */
  add(): void {
    const typed = addresses(this.email);
    const wrong: string[] = [];
    const tooMany: string[] = [];
    const nothingNew = typed.length > 0 && typed.every(email => this.isListed(email));
    for (const email of typed) {
      if (this.isListed(email)) continue;
      (!EMAIL.test(email) ? wrong : this.userEmails.length < MAX_EMAILS ? this.userEmails : tooMany).push(email);
    }
    this.email = (nothingNew ? typed : [...wrong, ...tooMany]).join(', ');
    this.emailError = nothingNew ? 'Already on the list'
      : wrong.length || !typed.length ? 'Enter a full email address'
        : tooMany.length ? `You can add at most ${MAX_EMAILS} addresses. Invite the others with the group's link.` : '';
  }

  private isListed(email: string): boolean {
    return [this.ownEmail, ...this.userEmails].some(listed => listed.toLowerCase() === email.toLowerCase());
  }

  /** Several addresses are added at once. The field itself would drop the line breaks between them. */
  paste(event: ClipboardEvent, field: HTMLInputElement): void {
    const pasted = event.clipboardData?.getData('text/plain') ?? '';
    if (addresses(pasted).length < 2) return;
    event.preventDefault();
    this.email = field.value.slice(0, field.selectionStart!) + pasted + field.value.slice(field.selectionEnd!);
    this.add();
  }

  save(): void {
    const groupName = this.groupName.trim();
    if (this.saving || !groupName) return;
    if (addresses(this.email).some(email => !this.isListed(email))) {
      this.add();
      if (this.emailError) return this.emailField.nativeElement.focus();
    }
    this.email = this.emailError = this.error = '';
    this.saving = true;
    this.splitzService.onCreateGroup(this.idempotencyKeys.addTo({ groupName, userEmails: this.userEmails })).pipe(
      switchMap(created => created?.groupId ? of(created.groupId) : this.findId(groupName))
    ).subscribe({
      next: groupId => {
        this.saving = false;
        this.close.emit();
        this.splitzService.show('Group created', 'success');
        if (groupId && !this.destroyed) this.router.navigate(['/group', this.userId, groupId]);
      },
      error: error => {
        this.saving = false;
        if (this.destroyed) this.splitzService.show(apiErrorMessage(error, "The group wasn't confirmed. Check your groups."), 'error', 5000);
        else this.error = apiErrorMessage(error, "The group wasn't confirmed. Try again, it won't be created twice.");
      }
    });
  }

  /** For an answer without the id: the newest group of that name */
  private findId(groupName: string): Observable<number | undefined> {
    return this.splitzService.onFetchDashboardData().pipe(
      map(({ groupWiseSummary }) => groupWiseSummary.filter(group => group.groupName === groupName).map(group => group.groupId).sort((a, b) => b - a)[0]),
      catchError(() => of(undefined))
    );
  }
}
