import { ComponentFixture, TestBed } from '@angular/core/testing';
import { configureAppTestBed } from 'src/testing/app-testing';

import { AutHttpCallComponent } from './aut-http-call.component';

describe('AutHttpCallComponent', () => {
  let component: AutHttpCallComponent;
  let fixture: ComponentFixture<AutHttpCallComponent>;

  beforeEach(async () => {
    await configureAppTestBed();

    fixture = TestBed.createComponent(AutHttpCallComponent);
    component = fixture.componentInstance;
    fixture.detectChanges();
  });

  it('should create', () => {
    expect(component).toBeTruthy();
  });
});
