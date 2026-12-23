import { ComponentFixture } from '@angular/core/testing';
import { HttpTestingController } from '@angular/common/http/testing';

/**
 * Presses the submit button of an open, filled form whose answers get lost, and checks what every form needs: one
 * request at a time, no closing meanwhile, the form still there afterwards, and the same Idempotency-Key until
 * `edit` changes the content. The form is the first <div> of the element `form`, or an app-dialog anywhere in it; its main
 * button may change its text while it is aria-busy.
 */
export function expectSavedOnce(fixture: ComponentFixture<any>, http: HttpTestingController, form: string, url: string, submitText: string, edit: () => void) {
  const refresh = () => {
    fixture.componentRef.changeDetectorRef.markForCheck();
    fixture.detectChanges();
  };
  const backdrop = () => fixture.nativeElement.querySelector(`${form} > div, ${form} dialog`) as HTMLElement | null;
  const buttons = () => [...backdrop()!.querySelectorAll('button')];
  const submit = () => buttons().filter(b => b.textContent!.trim() === submitText || b.ariaBusy === 'true').pop()!;
  const close = () => {
    const box = backdrop()!;
    [buttons()[0], buttons().find(b => b.textContent!.trim() === 'Cancel'), box].forEach(e => e?.click());
    if (box instanceof HTMLDialogElement && !box.open) box.dispatchEvent(new Event('close')); // the browser sends it a moment later
    refresh();
  };
  const lose = () => {
    submit().click();
    refresh();
    expect(submit().disabled).withContext('sending').toBeTrue();
    submit().click();
    close();
    expect(backdrop()).withContext('closed while saving').not.toBeNull();
    const sent = http.expectOne(url);
    sent.error(new ProgressEvent('error'));
    refresh();
    expect(submit().disabled).withContext('can try again').toBeFalse();
    expect(sent.request.body.idempotencyKey).toBeUndefined();
    return sent.request.headers.get('Idempotency-Key');
  };

  refresh();
  const key = lose();
  expect(key).toBeTruthy();
  expect(lose()).withContext('same content').toBe(key);
  edit();
  refresh();
  expect(lose()).withContext('edited').not.toBe(key);
  close();
  expect(backdrop()).withContext('can be closed again').toBeNull();
}
