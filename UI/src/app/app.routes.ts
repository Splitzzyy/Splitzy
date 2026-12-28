import { ActivatedRouteSnapshot, BaseRouteReuseStrategy, Routes, RedirectCommand } from '@angular/router';
import { Injectable, inject } from '@angular/core';
import { Router } from '@angular/router';
import { HomePageComponent } from './splitz/home-page/home-page.component';

/** Going from one group to another opens a new page, so nothing of the first one stays or arrives late. */
@Injectable()
export class PageReuseStrategy extends BaseRouteReuseStrategy {
    override shouldReuseRoute(next: ActivatedRouteSnapshot, current: ActivatedRouteSnapshot): boolean {
        return super.shouldReuseRoute(next, current) && next.params['groupId'] === current.params['groupId'];
    }
}

export const routes: Routes = [
    {
        path: 'welcome',
        component: HomePageComponent // in the first download: loaded later, a new visitor waits one more request for it
    },
    {
        path: 'login',
        loadComponent: () =>
            import('./splitz/login-page/login-page.component')
                .then(m => m.LoginPageComponent),
    },
    {
        path: 'register',
        loadComponent: () =>
            import('./splitz/register-page/register-page.component')
                .then(m => m.RegisterPageComponent),
    },
    {
        path: 'forgot-password',
        loadComponent: () =>
            import('./splitz/forgot-password/forgot-password.component')
                .then(m => m.ForgotPasswordComponent),
    },
    {
        path: 'setup-password',
        loadComponent: () =>
            import('./splitz/setup-password/setup-password.component')
                .then(m => m.SetupPasswordComponent),
    },
    {
        path: 'verify-email',
        loadComponent: () =>
            import('./splitz/verify-email/verify-email.component')
                .then(m => m.VerifyEmailComponent),
    },
    {
        path: 'join/:token',
        loadComponent: () =>
            import('./splitz/join-group/join-group.component')
                .then(m => m.JoinGroupComponent),
    },
    {
        path: 'terms',
        loadComponent: () =>
            import('./splitz/legal/terms.component')
                .then(m => m.TermsComponent),
    },
    {
        path: 'privacy',
        loadComponent: () =>
            import('./splitz/legal/privacy.component')
                .then(m => m.PrivacyComponent),
    },
    {
        path: '',
        canActivate: [() => {
            const router = inject(Router);
            const userId = localStorage.getItem('userId');
            if (!userId) {
                return new RedirectCommand(router.parseUrl('/welcome'));
            }
            return true;
        }],
        loadComponent: () =>
            import('./layout/main-layout/main-layout.component')
                .then(m => m.MainLayoutComponent),
        children: [
            { path: '', pathMatch: 'full', redirectTo: 'dashboard' },
            {
                path: 'dashboard',
                loadComponent: () =>
                    import('./splitz/dashboard/dashboard.component')
                        .then(m => m.DashboardComponent),
            },
            {
                path: 'recent-activity',
                loadComponent: () =>
                    import('./splitz/recentactivity/recentactivity.component')
                        .then(m => m.RecentactivityComponent),
            },
            {
                path: 'group/:userId/:groupId',
                loadComponent: () =>
                    import('./splitz/dashboard/groups/groups.component')
                        .then(m => m.GroupsComponent),
            },
            {
                path: 'all-groups',
                loadComponent: () =>
                    import('./splitz/all-groups/all-groups.component')
                        .then(m => m.AllGroupsComponent),
            },
            {
                path: 'profile',
                loadComponent: () =>
                    import('./splitz/profile/profile.component')
                        .then(m => m.ProfileComponent),
            },
        ],
    },
    { path: '**', redirectTo: '/dashboard' },
];
