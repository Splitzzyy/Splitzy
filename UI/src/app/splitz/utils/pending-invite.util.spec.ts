import { Router, provideRouter } from '@angular/router';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { SplitzService } from '../services/splitz.service';
import { TokenRefreshService } from '../services/token-refresh.service';
import { environment } from '../../../environments/environment';
import { pendingInviteToken, savePendingInvite } from './pending-invite.util';

const TOKEN = 'abcdefghijklmnopqrs_-1';

describe('returning to an invite after signing in (#236)', () => {
  let service: SplitzService;
  let navigate: jasmine.Spy;

  beforeEach(() => {
    localStorage.clear();
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([])] });
    service = TestBed.inject(SplitzService);
    navigate = spyOn(TestBed.inject(Router), 'navigateByUrl');
  });

  afterEach(() => {
    localStorage.clear();
    sessionStorage.clear();
  });

  it('goes to the invite opened before, else to the dashboard', () => {
    service.redirectToDashboard();
    expect(navigate).toHaveBeenCalledWith('/dashboard', { replaceUrl: true });

    savePendingInvite(TOKEN);
    service.redirectToDashboard();
    expect(navigate).toHaveBeenCalledWith(`/join/${TOKEN}`, { replaceUrl: true });
  });

  it('goes there after Google sign-in too', () => {
    savePendingInvite(TOKEN);
    spyOn(TestBed.inject(TokenRefreshService), 'startAutoRefresh');
    service.handleGoogleSignIn({ credential: `h.${btoa(JSON.stringify({ email: 'ann@example.com', name: 'Ann' }))}.s` });
    TestBed.inject(HttpTestingController).expectOne(`${environment.apiBaseUrl}${environment.endpoints.GOOGLELOGIN}`)
      .flush({ success: true, data: { id: 1, token: 't' } });

    expect(navigate).toHaveBeenCalledOnceWith(`/join/${TOKEN}`, { replaceUrl: true });
  });

  // Whatever ends up in storage, the redirect stays inside the app
  for (const token of ['https://evil.example', '//evil.example', '../dashboard', 'javascript:alert(1)', TOKEN + '/x', '', null, 5]) {
    it(`ignores and drops the stored value ${JSON.stringify(token)}`, () => {
      localStorage.setItem('pendingInvite', JSON.stringify({ token, at: Date.now() }));
      service.redirectToDashboard();
      expect(navigate).toHaveBeenCalledOnceWith('/dashboard', { replaceUrl: true });
      expect(localStorage.getItem('pendingInvite')).toBeNull();
    });
  }

  for (const stored of ['not json', 'null', JSON.stringify({ token: TOKEN }), 
    JSON.stringify({ token: TOKEN, at: Date.now() - 25 * 3600 * 1000 }), JSON.stringify({ token: TOKEN, at: Date.now() + 3600 * 1000 })]) {
    it(`ignores an old or broken entry: ${stored.slice(0, 20)}`, () => {
      localStorage.setItem('pendingInvite', stored);
      expect(pendingInviteToken()).toBeNull();
    });
  }
});
