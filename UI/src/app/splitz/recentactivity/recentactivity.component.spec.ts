import { provideHttpClient } from '@angular/common/http';
import { provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { ComponentFixture, TestBed } from '@angular/core/testing';

import { RecentactivityComponent } from './recentactivity.component';

describe('RecentactivityComponent', () => {
  let component: RecentactivityComponent;
  let fixture: ComponentFixture<RecentactivityComponent>;

  beforeEach(async () => {
    await TestBed.configureTestingModule({
      imports: [RecentactivityComponent],
      providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([])]
    })
    .compileComponents();

    fixture = TestBed.createComponent(RecentactivityComponent);
    component = fixture.componentInstance;
    fixture.detectChanges();
  });

  it('should create', () => {
    expect(component).toBeTruthy();
  });

  // #236
  it('quotes expense names, but not who joined, left or was removed', () => {
    const row = (action: string, expenseName: string) =>
      ({ actor: 'Ann', action, expenseName, groupName: 'Trip', createdAt: '2026-01-01', impact: { type: 'info' as const, amount: 0 } });
    component.showLoader = false;
    component.activityData = [row('added', 'Dinner'), row('joined', 'via link'), row('left', 'the group'), row('removed', 'Bob')];
    fixture.componentRef.changeDetectorRef.markForCheck();
    fixture.detectChanges();

    const text = fixture.nativeElement.textContent.replace(/\s+/g, ' ');
    for (const line of ['Ann added "Dinner" in', 'Ann joined via link in', 'Ann left the group in', 'Ann removed Bob in'])
      expect(text).toContain(line);
  });
});
