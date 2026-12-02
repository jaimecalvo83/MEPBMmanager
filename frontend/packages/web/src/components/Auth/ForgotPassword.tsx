import { useState } from 'react';
import { authApi } from '../../api/client';
import { useLang } from '../../i18n/lang';

export default function ForgotPassword() {
  const { t } = useLang();
  const [email, setEmail] = useState('');
  const [sent, setSent] = useState(false);
  const [loading, setLoading] = useState(false);

  const handleSubmit = async (e: React.FormEvent) => {
    e.preventDefault();
    setLoading(true);
    try {
      await authApi.forgotPassword(email);
      setSent(true);
    } finally {
      setLoading(false);
    }
  };

  return (
    <div className="min-h-screen flex items-center justify-center">
      <form onSubmit={handleSubmit} className="bg-gray-800 p-8 rounded-lg shadow-xl w-96 space-y-4">
        <h1 className="text-2xl font-bold text-center text-mepbm-gold">{t('auth.forgotPassword')}</h1>
        <p className="text-center text-gray-400 text-sm">{t('auth.forgotSubtitle')}</p>
        {sent ? (
          <p className="text-green-400 text-sm text-center">{t('auth.resetLinkSent')}</p>
        ) : (
          <>
            <input
              type="email"
              placeholder={t('auth.email')}
              value={email}
              onChange={(e) => setEmail(e.target.value)}
              className="w-full p-3 bg-gray-700 rounded border border-gray-600 focus:border-mepbm-gold focus:outline-none"
              required
            />
            <button
              type="submit"
              disabled={loading}
              className="w-full p-3 bg-mepbm-gold text-gray-900 font-bold rounded hover:bg-yellow-400 transition disabled:opacity-50"
            >
              {loading ? t('auth.sending') : t('auth.sendResetLink')}
            </button>
          </>
        )}
        <p className="text-center text-gray-400 text-sm">
          <a href="/login" className="text-mepbm-gold hover:underline">{t('auth.backToLogin')}</a>
        </p>
      </form>
    </div>
  );
}
