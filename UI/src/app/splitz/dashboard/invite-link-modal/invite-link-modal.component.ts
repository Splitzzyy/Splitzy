import { DatePipe } from '@angular/common';
import { Component, DestroyRef, EventEmitter, Input, OnInit, Output, inject } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { Observable } from 'rxjs';
import { SplitzService } from '../../services/splitz.service';
import { InviteLink } from '../../splitz.model';
import { apiErrorMessage } from '../../utils/api-error.util';

/** "Invite via link" (#236): copy or share the group's link; reset or disable it for those who may (canManage). */
@Component({
  selector: 'app-invite-link-modal',
  imports: [DatePipe],
  templateUrl: './invite-link-modal.component.html'
})
export class InviteLinkModalComponent implements OnInit {
  @Input() groupId!: number;
  @Input() groupName = '';
  @Output() close = new EventEmitter<void>();

  link: InviteLink | null = null;
  busy = false;
  errorMessage = '';
  confirming: 'reset' | 'disable' | null = null;
  readonly canShare = typeof navigator.share === 'function';

  private readonly destroyRef = inject(DestroyRef);

  constructor(private splitzService: SplitzService) { }

  ngOnInit(): void {
    this.run(this.splitzService.getInviteLink(this.groupId));
  }

  reset(): void {
    this.run(this.splitzService.resetInviteLink(this.groupId));
  }

  disable(): void {
    this.run(this.splitzService.disableInviteLink(this.groupId));
  }

  async copy(): Promise<void> {
    try {
      await navigator.clipboard.writeText(this.link!.url!);
      this.splitzService.show('Link copied', 'success');
    } catch {
      this.splitzService.show('Could not copy. Select the link and copy it.', 'error');
    }
  }

  async share(): Promise<void> {
    try {
      await navigator.share({ title: 'Splitzy', text: `Join "${this.groupName}" on Splitzy`, url: this.link!.url! });
    } catch { /* closed without sharing */ }
  }

  private run(request: Observable<InviteLink>): void {
    this.confirming = null;
    this.errorMessage = '';
    if (!navigator.onLine) { // the request would be queued for later
      this.errorMessage = 'You are offline. Try again when you are connected.';
      return;
    }
    this.busy = true;
    request.pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: link => {
        this.link = link;
        this.busy = false;
      },
      error: error => {
        this.errorMessage = apiErrorMessage(error, 'Something went wrong. Please try again.');
        this.busy = false;
      }
    });
  }
}
