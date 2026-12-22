import { ComponentFixture, TestBed } from '@angular/core/testing';

import { NetworkStatusBannerComponent } from './network-status-banner.component';

describe('NetworkStatusBannerComponent', () => {
  let component: NetworkStatusBannerComponent;
  let fixture: ComponentFixture<NetworkStatusBannerComponent>;

  beforeEach(async () => {
    await TestBed.configureTestingModule({
      imports: [NetworkStatusBannerComponent]
    })
    .compileComponents();

    fixture = TestBed.createComponent(NetworkStatusBannerComponent);
    component = fixture.componentInstance;
    fixture.detectChanges();
  });

  it('should create', () => {
    expect(component).toBeTruthy();
  });

  it('says that nothing can be saved offline, and promises no sync', () => {
    window.dispatchEvent(new Event('offline'));
    fixture.detectChanges();
    expect(fixture.nativeElement.textContent).toContain('You are offline. Changes can\'t be saved until you reconnect.');

    window.dispatchEvent(new Event('online'));
    fixture.detectChanges();
    expect(fixture.nativeElement.textContent).toContain('Back online.');
    expect(fixture.nativeElement.textContent).not.toContain('ync');
  });
});
