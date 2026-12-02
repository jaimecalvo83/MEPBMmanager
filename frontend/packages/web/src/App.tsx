import { useEffect, useRef } from 'react';
import { Routes, Route, Navigate } from 'react-router-dom';
import { useAuthStore } from './stores/authStore';
import { authApi } from './api/client';
import Login from './components/Auth/Login';
import Register from './components/Auth/Register';
import ForgotPassword from './components/Auth/ForgotPassword';
import ResetPassword from './components/Auth/ResetPassword';
import Dashboard from './components/Dashboard/Dashboard';
import GameView from './components/GameView/GameView';

function App() {
  const { token, setAuth } = useAuthStore();
  const validatedFor = useRef<string | null>(null);

  // Revalida la sesión persistida contra /auth/me: refresca rol e idioma y
  // detecta tokens caducados o revocados (el interceptor 401 ya limpia y redirige).
  useEffect(() => {
    if (!token || validatedFor.current === token) return;
    validatedFor.current = token;
    authApi.me()
      .then(({ data }) => {
        if (data?.user) setAuth(token, data.user);
      })
      .catch(() => {});
  }, [token, setAuth]);

  return (
    <div className="min-h-screen bg-gray-900 text-gray-100">
      <Routes>
        <Route path="/login" element={!token ? <Login /> : <Navigate to="/" />} />
        <Route path="/register" element={!token ? <Register /> : <Navigate to="/" />} />
        <Route path="/forgot-password" element={!token ? <ForgotPassword /> : <Navigate to="/" />} />
        <Route path="/reset-password" element={!token ? <ResetPassword /> : <Navigate to="/" />} />
        <Route path="/" element={token ? <Dashboard /> : <Navigate to="/login" />} />
        <Route path="/game/:id" element={token ? <GameView /> : <Navigate to="/login" />} />
      </Routes>
    </div>
  );
}

export default App;
