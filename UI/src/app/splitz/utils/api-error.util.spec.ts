import { apiErrorMessage } from './api-error.util';

describe('apiErrorMessage', () => {
  it('uses a plain-string error body', () => {
    expect(apiErrorMessage({ error: 'Group name cannot be longer than 100 characters' }, 'x'))
      .toBe('Group name cannot be longer than 100 characters');
  });

  it('uses the message of an object body', () => {
    expect(apiErrorMessage({ error: { message: 'Invalid category' } }, 'x')).toBe('Invalid category');
  });

  it('falls back when there is no usable message', () => {
    expect(apiErrorMessage({ error: null }, 'Failed')).toBe('Failed');
    expect(apiErrorMessage({ error: '  ' }, 'Failed')).toBe('Failed');
    expect(apiErrorMessage({ error: { title: 'Bad Request' } }, 'Failed')).toBe('Failed');
    expect(apiErrorMessage({ error: '<html><h1>502 Bad Gateway</h1></html>' }, 'Failed')).toBe('Failed');
    expect(apiErrorMessage(undefined, 'Failed')).toBe('Failed');
  });
});
