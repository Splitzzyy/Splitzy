import { Component, OnInit } from '@angular/core';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { LoaderComponent } from '../loader/loader.component';
import { SplitzService } from '../services/splitz.service';
import { InvitePreview } from '../splitz.model';
import { clearPendingInvite, isInviteToken, savePendingInvite } from '../utils/pending-invite.util';

/** /join/:token, the page of a group invite link (#236). Works signed out: it asks to sign in and comes back. */
@Component({
  selector: 'app-join-group',
  imports: [RouterLink, LoaderComponent],
  templateUrl: './join-group.component.html'
})
export class JoinGroupComponent implements OnInit {
  state: 'loading' | 'signedOut' | 'preview' | 'error' = 'loading';
  preview: InvitePreview | null = null;
  errorMessage = '';
  canRetry = false;
  joining = false;
  token = '';
  readonly isAndroid = /Android/i.test(navigator.userAgent);

  constructor(private route: ActivatedRoute, private router: Router, private splitzService: SplitzService) { }

  ngOnInit(): void {
    this.token = this.route.snapshot.paramMap.get('token') ?? '';
    if (!isInviteToken(this.token)) {
      this.errorMessage = 'This invite link is not complete. Check it, or ask for a new one.';
      this.state = 'error';
      return;
    }

    savePendingInvite(this.token); // also when signed in: the session may turn out to have ended
    if (this.splitzService.isLoggedIn()) this.loadPreview();
    else this.state = 'signedOut';
  }

  get appLink(): string {
    return `splitzy-native://join/${this.token}`;
  }

  loadPreview(): void {
    if (this.offline()) return;
    this.state = 'loading';
    this.splitzService.previewInvite(this.token).subscribe({
      next: preview => {
        clearPendingInvite();
        this.preview = preview;
        this.state = 'preview';
      },
      error: error => this.fail(error)
    });
  }

  join(): void {
    if (this.joining || this.offline()) return;
    this.joining = true;
    this.splitzService.joinGroup(this.token).subscribe({
      next: joined => {
        this.splitzService.show(`You joined ${joined.groupName}`, 'success');
        this.openGroup(joined.groupId);
      },
      error: error => {
        this.joining = false;
        this.fail(error);
      }
    });
  }

  openGroup(groupId: number): void {
    this.router.navigate(['/group', this.splitzService.getUserId(), groupId], { replaceUrl: true });
  }

  /** Offline, writes are queued for later (offline.interceptor); joining must happen now or not at all. */
  private offline(): boolean {
    if (navigator.onLine) return false;
    this.fail(null);
    return true;
  }

  private fail(error: any): void {
    // A code means the API refused the link; anything else may work on another try
    const refused = !!error?.error?.code;
    if (refused) clearPendingInvite();
    this.canRetry = !refused;
    this.errorMessage = refused ? error.error.message : 'Could not open the invite. Check your connection and try again.';
    this.state = 'error';
  }
}
