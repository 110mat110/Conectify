import { ComponentFixture, TestBed } from '@angular/core/testing';
import { configureAppTestBed } from 'src/testing/app-testing';

import { DebugMessagesComponent } from './debug-messages.component';

describe('DebugMessagesComponent', () => {
  let component: DebugMessagesComponent;
  let fixture: ComponentFixture<DebugMessagesComponent>;

  beforeEach(async () => {
    await configureAppTestBed();
  });

  beforeEach(() => {
    fixture = TestBed.createComponent(DebugMessagesComponent);
    component = fixture.componentInstance;
    fixture.detectChanges();
  });

  it('should create', () => {
    expect(component).toBeTruthy();
  });
});
