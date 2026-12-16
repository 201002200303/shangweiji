import React from 'react';
import ReactDOM from 'react-dom/client';
import 'uplot/dist/uPlot.min.css';
import App from './App';
import './index.css';

import {workspace} from './utils/workspace';

void workspace.open().then(()=>ReactDOM.createRoot(document.getElementById('root')!).render(
  <React.StrictMode>
    <App />
  </React.StrictMode>
));
