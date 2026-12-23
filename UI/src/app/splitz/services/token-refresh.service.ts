import { Injectable, Injector, NgZone, inject } from '@angular/core';
import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { defer, EMPTY, fromEvent, merge, Observable, of, throwError, timer, Subscription } from 'rxjs';
import { switchMap, catchError, filter, tap, finalize, shareReplay } from 'rxjs/operators';
import { environment } from '../../../environments/environment';
import { JwtDecoderService } from './jwt-decoder.service';
import { TokenStorageService } from './token-storage.service';
import { SplitzService } from './splitz.service';

@Injectable({
    providedIn: 'root'
})
export class TokenRefreshService {
    private refreshSubscription: Subscription | null = null;
    private inFlightRefresh$: Observable<any> | null = null;

    private readonly REFRESH_BEFORE_EXPIRY = environment.REFRESH_BEFORE_EXPIRY;
    private readonly REFRESH_API_URL = `${environment.apiBaseUrl}${environment.endpoints.REFRESH}`;
    private readonly MAX_RETRY_ATTEMPTS = 3;

    private readonly jwtDecoder = inject(JwtDecoderService);
    private readonly tokenStorage = inject(TokenStorageService);
    private readonly injector = inject(Injector); // SplitzService injects this service, so it is looked up when needed
    private readonly zone = inject(NgZone);

    constructor(private http: HttpClient) { }

    /**
     * Starts automatic token refresh based on JWT expiration time
     * Dynamically calculates refresh interval from token's exp claim
     */
    startAutoRefresh(): void {
        this.stopAutoRefresh();

        const token = this.tokenStorage.getToken();
        if (!token) {
            console.warn('No token available for auto-refresh');
            return;
        }

        const timeUntilExpiration = this.jwtDecoder.getTimeUntilExpiration(token);
        if (!timeUntilExpiration) {
            console.error('Could not determine token expiration time');
            return;
        }

        // Calculate when to refresh (REFRESH_BEFORE_EXPIRY before expiration)
        const refreshIn = Math.max(0, timeUntilExpiration - this.REFRESH_BEFORE_EXPIRY);
        
        console.log(`Token will expire in ${Math.round(timeUntilExpiration / 1000)}s, refreshing in ${Math.round(refreshIn / 1000)}s`);

        // First refresh after calculated interval, then every REFRESH_BEFORE_EXPIRY
        // and on reconnecting if a refresh came due meanwhile
        this.refreshSubscription = merge(
            timer(refreshIn, this.REFRESH_BEFORE_EXPIRY),
            fromEvent(window, 'online').pipe(filter(() => this.isRefreshDue()))
        ).pipe(
                filter(() => navigator.onLine), // offline: try again at the next tick
                // An error would end the timer: skip this tick instead (a rejected refresh has stopped it already)
                switchMap(() => this.sharedRefresh().pipe(catchError(() => EMPTY)))
            ).subscribe({
                next: response => {
                    if (response.accessToken) {
                        this.tokenStorage.setToken(response.accessToken);
                        console.log('Token refreshed successfully');
                        
                        // Schedule next refresh based on new token expiration
                        this.scheduleNextRefresh();
                    }
                }
            });
    }

    /** Whether the stored token has expired or is about to. */
    private isRefreshDue(): boolean {
        const token = this.tokenStorage.getToken();
        return !!token && this.jwtDecoder.isTokenExpired(token, this.REFRESH_BEFORE_EXPIRY / 1000);
    }

    /**
     * Stops automatic token refresh
     */
    stopAutoRefresh(): void {
        if (this.refreshSubscription) {
            this.refreshSubscription.unsubscribe();
            this.refreshSubscription = null;
        }
    }

    /**
     * Manually refresh token (e.g., when receiving 401 error)
     * Automatically retries failed requests
     * @param rejectedToken the access token the failed request sent; a newer valid token stored meanwhile is reused
     */
    refreshTokenManually(rejectedToken?: string | null): Observable<any> {
        return this.sharedRefresh(rejectedToken);
    }

    /**
     * One refresh at a time. The refresh token rotates on every call, so a second request with the same cookie
     * would be rejected and log the user out: callers that arrive while a refresh is running share its result.
     */
    private sharedRefresh(rejectedToken?: string | null): Observable<any> {
        if (!this.inFlightRefresh$) {
            this.inFlightRefresh$ = this.refreshAcrossTabs(rejectedToken).pipe(
                finalize(() => this.inFlightRefresh$ = null),
                shareReplay({ bufferSize: 1, refCount: false })
            );
        }
        return this.inFlightRefresh$;
    }

    /**
     * Same rule across browser tabs: they share the cookie and the token in localStorage, and their auto-refresh
     * timers fire together. Tabs take turns through a Web Lock; a tab that waited reuses the token another tab
     * stored meanwhile instead of sending the cookie that tab has just rotated.
     */
    private refreshAcrossTabs(rejectedToken?: string | null): Observable<any> {
        const tokenBefore = rejectedToken ?? this.tokenStorage.getToken();
        return this.withLock(() => {
            const current = this.tokenStorage.getToken();
            return current && current !== tokenBefore
                && !this.jwtDecoder.isTokenExpired(current, this.REFRESH_BEFORE_EXPIRY / 1000)
                ? of({ accessToken: current })
                : this.performTokenRefresh();
        });
    }

    /**
     * Sends a request that ends the current session and answers with a new one; the caller stores its token in the
     * request's pipe. It takes the lock, so no refresh sends the old cookie meanwhile, and one that waited reuses the
     * new token. The interceptor leaves a 401 of this request alone (its refresh would wait for this very lock): the
     * expired access token is renewed here, once.
     */
    replaceSession<T>(request: Observable<T>): Observable<T> {
        return this.withLock(() => request.pipe(
            catchError(error => error?.status === 401
                ? this.performTokenRefresh().pipe(switchMap(() => request))
                : throwError(() => error))
        ));
    }

    /** Runs the work while no other tab, and nothing else in this one, holds the lock. */
    private withLock<T>(work: () => Observable<T>): Observable<T> {
        const locks = typeof navigator !== 'undefined' ? navigator.locks : undefined;
        if (!locks) {
            return defer(work);
        }

        return new Observable<T>(subscriber => {
            let release!: () => void;
            const held = new Promise<void>(resolve => (release = resolve));
            let inner: Subscription | undefined;

            // The browser calls back outside the Angular zone, where an answer would not update the page
            locks.request('splitzy-token-refresh', () => this.zone.run(() => {
                if (subscriber.closed) {
                    return;
                }
                inner = work().subscribe(subscriber);
                return held;
            })).catch(error => subscriber.error(error)); // the work could not start, or the browser refused the lock

            return () => {
                inner?.unsubscribe();
                release();
            };
        });
    }

    /**
     * Core token refresh logic with error handling. Only a rejected refresh ends the session: no connection, a
     * timeout or a server error says nothing about it, so those only fail this refresh.
     */
    private performTokenRefresh(attempt = 0): Observable<any> {
        return this.http.post(
            this.REFRESH_API_URL,
            {},
            {
                withCredentials: true
            }
        ).pipe(
            tap((response: any) => {
                console.log('Token refresh response received', response);
                // Stored here (not only by callers) so a tab waiting for the lock finds it
                if (response?.accessToken) {
                    this.tokenStorage.setToken(response.accessToken);
                }
            }),
            catchError(error => {
                console.error('Refresh API error:', error);
                
                if (error instanceof HttpErrorResponse && (error.status === 401 || error.status === 403)) {
                    console.error('Refresh token invalid or expired');
                    this.injector.get(SplitzService).clearLocalSession();
                    throw error;
                }

                if (!navigator.onLine || attempt >= this.MAX_RETRY_ATTEMPTS) {
                    throw error;
                }

                console.warn(`Retrying token refresh (attempt ${attempt + 1}/${this.MAX_RETRY_ATTEMPTS})`);
                return timer(2000).pipe(
                    switchMap(() => this.performTokenRefresh(attempt + 1))
                );
            })
        );
    }

    /**
     * Schedules the next refresh based on current token expiration
     */
    private scheduleNextRefresh(): void {
        const token = this.tokenStorage.getToken();
        if (token) {
            // Restart auto refresh with updated token expiration time
            this.startAutoRefresh();
        }
    }
}
