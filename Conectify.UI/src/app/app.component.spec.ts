import { TestBed } from '@angular/core/testing';
import { configureAppTestBed } from 'src/testing/app-testing';
import { AppComponent } from './app.component';

describe('AppComponent', () => {
  beforeEach(async () => {
    await configureAppTestBed();
  });

  it('should create the app', () => {
    const fixture = TestBed.createComponent(AppComponent);
    expect(fixture.componentInstance).toBeTruthy();
  });

  it(`should show 'Conectify' in the toolbar`, () => {
    const fixture = TestBed.createComponent(AppComponent);
    fixture.detectChanges();
    expect(fixture.nativeElement.querySelector('mat-toolbar h1')?.textContent?.trim()).toEqual('Conectify');
  });
});
