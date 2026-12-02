import { useEffect, useMemo, useState } from 'react';
import { useOrders, useSubmitOrder, useCancelOrder, useValidateOrders, useEligibleOrders, useOrderEstimate, OrderFieldSpec } from '../../hooks/useOrders';
import { ORDER_DEFINITIONS } from '@MEPBMmanager/shared';
import { ORDER_SCHEMAS } from './orderSchemas';
import { OrderDropdownTip, OrderInfoTip, orderName, orderHelp } from './OrderInfoTip';
import SearchSelect from './SearchSelect';
import ValidationModal from './ValidationModal';
import { useQueryClient } from 'react-query';
import { useLang, charTypeLabel, statusLabel } from '../../i18n/lang';

interface Character {
  id: string;
  name: string;
  type: string;
  commandSkill: number;
  agentSkill: number;
  emissarySkill: number;
  mageSkill: number;
  locationHex: string;
}

interface OrdersPanelProps {
  gameId: string;
  characters: Character[];
  nationId?: string;
}

function useDebouncedValue<T>(value: T, delayMs: number): T {
  const [debounced, setDebounced] = useState(value);
  useEffect(() => {
    const t = setTimeout(() => setDebounced(value), delayMs);
    return () => clearTimeout(t);
  }, [value, delayMs]);
  return debounced;
}

function parseParams(raw: unknown): Record<string, unknown> {
  if (!raw) return {};
  if (typeof raw === 'object') return raw as Record<string, unknown>;
  try {
    return JSON.parse(String(raw));
  } catch {
    return {};
  }
}

function FieldLabel({ text, required }: { text: string; required?: boolean }) {
  return <label className="block text-sm text-gray-400 mb-1">{text}{required ? ' *' : ''}</label>;
}

function FieldHelp({ text }: { text?: string }) {
  if (!text) return null;
  return <p className="text-xs text-gray-500 mt-1">{text}</p>;
}

interface FieldProps {
  field: OrderFieldSpec;
  value: unknown;
  label?: string;
  help?: string;
  onChange: (v: unknown) => void;
}

function NumberField({ field: f, value, label, help, maxAmount, onMax, onChange }: FieldProps & {
  maxAmount?: number | null; onMax: () => void;
}) {
  const { t } = useLang();
  return (
    <div>
      <FieldLabel text={label ?? f.label} required={f.required} />
      <div className="flex gap-2">
        <input
          type="text"
          inputMode="numeric"
          pattern="[0-9]*"
          autoComplete="off"
          value={typeof value === 'number' ? value : ''}
          onChange={(e) => {
            // Solo enteros: sin letras, sin decimales, sin signos.
            const digits = e.target.value.replace(/[^0-9]/g, '');
            onChange(digits === '' ? undefined : parseInt(digits, 10));
          }}
          className="flex-1 p-2 bg-gray-700 rounded border border-gray-600"
        />
        {f.key === 'amount' && maxAmount != null && (
          <button onClick={onMax} className="px-3 py-1 bg-gray-600 text-xs rounded hover:bg-gray-500" title={t('ord.maxTitle')}>
            {t('ord.maxBtn', { x: maxAmount })}
          </button>
        )}
      </div>
      <FieldHelp text={help} />
    </div>
  );
}

function SelectField({ field: f, value, label, help, onChange }: FieldProps) {
  const { t } = useLang();
  return (
    <div>
      <FieldLabel text={label ?? f.label} required={f.required} />
      <SearchSelect
        value={typeof value === 'string' ? value : ''}
        options={(f.options ?? []).map((o) => ({ value: o.value, label: o.label }))}
        onChange={(v) => onChange(v || undefined)}
        placeholder={t('ord.selectPh')}
      />
      <FieldHelp text={help} />
    </div>
  );
}

function MultiField({ field: f, value, help, onChange }: FieldProps) {
  const selected: string[] = Array.isArray(value) ? (value as string[]) : [];
  const toggle = (v: string) => {
    onChange(selected.includes(v) ? selected.filter((x) => x !== v) : [...selected, v]);
  };
  return (
    <div>
      <FieldLabel text={f.label} required={f.required} />
      <div className="flex flex-wrap gap-2">
        {(f.options ?? []).map((o) => (
          <label key={o.value} className={`px-2 py-1 rounded text-xs cursor-pointer border ${selected.includes(o.value) ? 'bg-mepbm-gold text-gray-900 border-mepbm-gold' : 'bg-gray-700 text-gray-300 border-gray-600'}`}>
            <input type="checkbox" className="hidden" checked={selected.includes(o.value)} onChange={() => toggle(o.value)} />
            {o.label}
          </label>
        ))}
      </div>
      <FieldHelp text={help} />
    </div>
  );
}

function FlagField({ field: f, value, onChange }: FieldProps) {
  return (
    <label className="flex items-center gap-2 text-sm text-gray-300">
      <input type="checkbox" checked={value === true} onChange={(e) => onChange(e.target.checked ? true : undefined)} className="rounded" />
      {f.label}
    </label>
  );
}

function TextField({ field: f, value, label, help, placeholder, suggestNames, characterId, onChange }: FieldProps & {
  placeholder?: string; suggestNames?: string[] | null; characterId: string;
}) {
  const { t } = useLang();
  const listId = f.key === 'name' && suggestNames ? `names-${characterId}-${f.key}` : undefined;
  return (
    <div>
      <FieldLabel text={label ?? f.label} required={f.required} />
      <input
        type="text"
        value={typeof value === 'string' ? value : ''}
        placeholder={placeholder ?? (f.kind === 'hex' ? t('common.hexExample') : '')}
        onChange={(e) => onChange(e.target.value || undefined)}
        className="w-full p-2 bg-gray-700 rounded border border-gray-600"
        list={listId}
      />
      {listId && (
        <datalist id={listId}>
          {suggestNames!.map((n) => <option key={n} value={n} />)}
        </datalist>
      )}
      <FieldHelp text={help} />
    </div>
  );
}

function OrderComposer({
  gameId,
  character,
  afterOrder,
  slotLabel,
  onSubmitted,
  pendingOrders,
}: {
  gameId: string;
  character: Character;
  afterOrder?: { code: number; parameters: Record<string, unknown> };
  slotLabel: string;
  onSubmitted: () => void;
  pendingOrders?: Array<{ code: number; parameters: unknown }>;
}) {
  const { t, lang } = useLang();
  const queryClient = useQueryClient();
  const submitOrder = useSubmitOrder(gameId);
  const [orderCode, setOrderCode] = useState<number>(0);
  const [params, setParams] = useState<Record<string, unknown>>({});
  const [errModal, setErrModal] = useState(false);
  const [errSnap, setErrSnap] = useState<{ code: number; params: Record<string, unknown> } | null>(null);

  useEffect(() => {
    if (submitOrder.isError) setErrModal(true);
  }, [submitOrder.isError]);

  const { data: eligible, isError: eligError, error: eligErrDetail } = useEligibleOrders(gameId, character.id);
  const eligibleSet = useMemo(() => new Set((eligible ?? []).filter((e) => e.ok).map((e) => e.code)), [eligible]);
  const eligErrorMsg = eligError
    ? ((eligErrDetail as any)?.response?.data?.error || t('ord.eligFail'))
    : null;
  const availableOrders = useMemo(
    () => ORDER_DEFINITIONS.filter((o) => eligibleSet.has(o.code)).sort((a, b) => a.code - b.code),
    [eligibleSet]
  );

  const paramsKey = useDebouncedValue(JSON.stringify(params), 400);
  const afterKey = afterOrder ? JSON.stringify(afterOrder) : 'none';
  const estimate = useOrderEstimate(gameId, character.id, orderCode, paramsKey, afterKey, () => ({
    parameters: JSON.parse(paramsKey),
    ...(afterOrder ? { afterOrder } : {}),
  }));

  const setParam = (key: string, value: unknown) => {
    setParams((prev) => {
      const next = { ...prev };
      if (value === '' || value === null || value === undefined) delete next[key];
      else next[key] = value;
      return next;
    });
  };

  const applyMax = () => {
    if (estimate.data?.maxAmount != null) setParam('amount', estimate.data.maxAmount);
  };

  const handleSubmit = async () => {
    if (!orderCode) return;
    setErrSnap({ code: orderCode, params: JSON.parse(JSON.stringify(params)) });
    try {
      await submitOrder.mutateAsync({
        characterId: character.id,
        code: orderCode,
        parameters: JSON.parse(JSON.stringify(params)),
      });
    } catch {
      return;
    }
    setOrderCode(0);
    setParams({});
    queryClient.invalidateQueries(['order-estimate', gameId]);
    onSubmitted();
  };

  const submitErrors: string[] =
    ((submitOrder.error as any)?.response?.data?.errors as string[] | undefined)
    ?? (((submitOrder.error as any)?.response?.data?.error as string | undefined)
      ? [(submitOrder.error as any).response.data.error as string]
      : [t('ord.submitFail')]);
  const closeErrModal = () => {
    setErrModal(false);
    submitOrder.reset();
  };

  const schema = orderCode > 0 ? ORDER_SCHEMAS[orderCode] : undefined;

  const usedProducts = useMemo(() => {
    const products = new Set<string>();
    for (const o of pendingOrders ?? []) {
      if (o.code === 960 || o.code === 965) {
        const p = parseParams(o.parameters);
        if (p.product && typeof p.product === 'string') {
          products.add(p.product.toLowerCase());
        }
      }
    }
    return products;
  }, [pendingOrders]);

  const renderField = (f: OrderFieldSpec) => {
    const value = params[f.key];
    const override = schema?.fields?.[f.key];
    const set = (v: unknown) => setParam(f.key, v);
    switch (f.kind) {
      case 'number':
        return <NumberField key={f.key} field={f} value={value} label={override?.label} help={override?.help}
          maxAmount={f.key === 'amount' ? estimate.data?.maxAmount : undefined} onMax={applyMax} onChange={set} />;
      case 'select': {
        const filteredOptions = (orderCode === 960 || orderCode === 965) && f.key === 'product'
          ? (f.options ?? []).filter((o) => !usedProducts.has(o.value.toLowerCase()))
          : f.options;
        const filteredField = { ...f, options: filteredOptions };
        return <SelectField key={f.key} field={filteredField} value={value} label={override?.label} help={override?.help} onChange={set} />;
      }
      case 'multiselect':
        return <MultiField key={f.key} field={f} value={value} help={override?.help} onChange={set} />;
      case 'flag':
        return <FlagField key={f.key} field={f} value={value} onChange={set} />;
      default:
        return <TextField key={f.key} field={f} value={value} label={override?.label} help={override?.help}
          placeholder={override?.placeholder} suggestNames={f.key === 'name' ? estimate.data?.suggestNames : undefined}
          characterId={character.id} onChange={set} />;
    }
  };

  const est = estimate.data;
  const costEntries = est ? Object.entries(est.costs ?? {}).filter(([, v]) => (v as number) !== 0) : [];
  // Drop params the current order/spell no longer asks for (e.g. switching lore spell).
  const requireKeys = est ? est.requires.map((f) => f.key).join(',') : '';
  useEffect(() => {
    if (!est) return;
    const keys = new Set(est.requires.map((f) => f.key));
    setParams((prev) => {
      const next = { ...prev };
      let changed = false;
      for (const k of Object.keys(next)) {
        if (!keys.has(k)) { delete next[k]; changed = true; }
      }
      return changed ? next : prev;
    });
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [requireKeys]);

  return (
    <div className="bg-gray-900 rounded p-3 border border-gray-700 space-y-3">
      <div className="flex items-center justify-between">
        <span className="text-sm font-bold text-gray-300">{slotLabel}</span>
        {eligible && <span className="text-xs text-gray-500">{t('ord.available', { n: availableOrders.length })}</span>}
      </div>
      {eligErrorMsg && (
        <p className="text-red-400 text-sm">{eligErrorMsg}</p>
      )}
      <SearchSelect
        value={orderCode > 0 ? String(orderCode) : ''}
        options={availableOrders.map((order) => ({
          value: String(order.code),
          label: `[${order.code}] ${order.abbreviation} - ${orderName(order.code, lang)}`,
          tooltip: <OrderDropdownTip gameId={gameId} characterId={character.id} code={order.code} />,
        }))}
        onChange={(v) => {
          setOrderCode(v === '' ? 0 : parseInt(v, 10));
          setParams({});
        }}
        placeholder={t('ord.selectOrder')}
      />
      {orderCode > 0 && (
        <div className="text-sm">
          <OrderInfoTip code={orderCode} requires={est?.requires} />
        </div>
      )}
      {orderHelp(orderCode, lang) && orderCode > 0 && (
        <p className="text-xs text-gray-400 italic">{orderHelp(orderCode, lang)}</p>
      )}

      {orderCode > 0 && estimate.isLoading && (
        <p className="text-gray-500 text-sm">{t('ord.loading')}</p>
      )}

      {orderCode > 0 && est && (
        <div className="space-y-3">
          {est.requires.map(renderField)}
          {(costEntries.length > 0 || est.expectedGold != null) && (
            <div className="text-sm bg-gray-800 rounded p-2 border border-gray-700">
              <span className="text-gray-400">{t('ord.cost')}</span>
              {costEntries.map(([k, v]) => (
                <span key={k} className="mr-3 text-yellow-300">{k}: {v}</span>
              ))}
              {est.expectedGold != null && (
                <span className="mr-3 text-green-400">{t('ord.expected', { x: est.expectedGold })}</span>
              )}
              {est.maxAmount != null && <span className="text-gray-500">{t('ord.max', { x: est.maxAmount })}</span>}
            </div>
          )}
          {est.warnings && est.warnings.length > 0 && (
            <div className="text-sm">
              {est.warnings.map((w, i) => <p key={i} className="text-yellow-400">• {w}</p>)}
            </div>
          )}
          {est.errors.length > 0 && (
            <div className="text-sm">
              {est.errors.map((e, i) => <p key={i} className="text-red-400">• {e}</p>)}
            </div>
          )}
        </div>
      )}

      <div>
        <button
          onClick={handleSubmit}
          disabled={!orderCode || submitOrder.isLoading || (est != null && !est.ok)}
          className="px-4 py-2 bg-mepbm-gold text-gray-900 font-bold rounded hover:bg-yellow-400 transition disabled:opacity-50"
        >
          {submitOrder.isLoading ? t('ord.submitting') : t('ord.submit', { slot: slotLabel })}
        </button>
        {estimate.isFetching && !estimate.isLoading && (
          <span className="ml-3 text-xs text-gray-500">{t('ord.updating')}</span>
        )}
        {est?.movedByFirstOrder && est.effectiveLocation && (
          <span className="ml-3 text-xs text-blue-300">{t('ord.moved', { x: est.effectiveLocation })}</span>
        )}
      </div>
      {submitOrder.isError && errModal && (
        <ValidationModal
          title={t('ord.submitInvalid')}
          items={[{
            heading: `[${errSnap?.code ?? orderCode}] ${orderName(errSnap?.code ?? orderCode, lang)}`,
            details: describeParams(errSnap?.params ?? {}, est?.requires, t),
            errors: submitErrors,
          }]}
          onClose={closeErrModal}
        />
      )}
    </div>
  );
}

function CharacterOrderCard({
  gameId,
  character,
  pending,
  onChanged,
}: {
  gameId: string;
  character: Character;
  pending: Array<{ id: string; code: number; parameters: unknown; status: string; submittedAt?: string }>;
  onChanged: () => void;
}) {
  const { t } = useLang();
  const queryClient = useQueryClient();

  const afterOrder = pending.length === 1
    ? { code: pending[0].code, parameters: parseParams(pending[0].parameters) }
    : undefined;

  // Orden de envío real (la 2ª depende de la 1ª): la primera no se puede
  // quitar mientras exista la segunda.
  const bySubmitted = [...pending].sort((a, b) =>
    String(a.submittedAt ?? '').localeCompare(String(b.submittedAt ?? '')));
  const firstId = bySubmitted.length > 1 ? bySubmitted[0].id : null;

  return (
    <div className="bg-gray-800 rounded-lg border border-gray-700 p-4">
      <div className="flex items-center justify-between flex-wrap gap-2 mb-3">
        <div>
          <span className="font-bold text-white">{character.name}</span>
          <span className="ml-2 text-xs text-gray-400">
            ({charTypeLabel(character.type, t)}) C:{character.commandSkill} A:{character.agentSkill} E:{character.emissarySkill} M:{character.mageSkill} @ {character.locationHex}
          </span>
        </div>
        <span className="text-xs text-gray-500">{t('ord.ordersCount', { n: pending.length })}</span>
      </div>

      {pending.length === 0 && (
        <OrderComposer
          gameId={gameId}
          character={character}
          slotLabel={t('ord.slot1')}
          onSubmitted={onChanged}
          pendingOrders={[]}
        />
      )}

      {pending.length >= 1 && (
        <div className="mb-3 space-y-2">
          {pending.map((o, i) => (
            <PendingOrderLine
              key={o.id}
              gameId={gameId}
              characterId={character.id}
              order={o}
              index={i}
              disableCancel={o.id === firstId}
              onChanged={() => {
                queryClient.invalidateQueries(['order-estimate', gameId]);
                onChanged();
              }}
            />
          ))}
        </div>
      )}

      {pending.length === 1 && afterOrder && (
        <OrderComposer
          gameId={gameId}
          character={character}
          afterOrder={afterOrder}
          slotLabel={t('ord.slot2')}
          onSubmitted={onChanged}
          pendingOrders={pending.map((o) => ({ code: o.code, parameters: o.parameters }))}
        />
      )}

      {pending.length >= 2 && (
        <p className="text-yellow-400 text-sm">{t('ord.twoSubmitted')}</p>
      )}
    </div>
  );
}

function humanParamValue(f: OrderFieldSpec, v: unknown, t: (key: 'ord.yes' | 'ord.no') => string): string {
  if (f.kind === 'select') {
    const o = (f.options ?? []).find((o) => o.value === String(v));
    return o ? o.label : String(v);
  }
  if (f.kind === 'multiselect' && Array.isArray(v)) {
    return v.map((x) => (f.options ?? []).find((o) => o.value === String(x))?.label ?? String(x)).join(', ');
  }
  if (typeof v === 'boolean') return v ? t('ord.yes') : t('ord.no');
  return String(v);
}

function describeParams(stored: Record<string, unknown>, requires: OrderFieldSpec[] | null | undefined, t: (key: 'ord.yes' | 'ord.no') => string): string {
  if (!requires) {
    const entries = Object.entries(stored ?? {});
    if (entries.length === 0) return '';
    return entries.map(([k, v]) => `${k}: ${Array.isArray(v) ? (v as unknown[]).join(', ') : String(v)}`).join(' · ');
  }
  const parts: string[] = [];
  for (const f of requires) {
    const v = stored[f.key];
    if (v === undefined || v === null || v === '') continue;
    parts.push(`${f.label}: ${humanParamValue(f, v, t)}`);
  }
  return parts.length > 0 ? parts.join(' · ') : JSON.stringify(stored);
}

function PendingOrderLine({ gameId, characterId, order, index, disableCancel, onChanged }: {
  gameId: string;
  characterId: string;
  order: { id: string; code: number; parameters: unknown; status: string };
  index: number;
  disableCancel?: boolean;
  onChanged: () => void;
}) {
  const { t } = useLang();
  const cancelOrder = useCancelOrder(gameId);
  const stored = parseParams(order.parameters);
  const paramsKey = JSON.stringify(stored);
  const est = useOrderEstimate(gameId, characterId, order.code, paramsKey, 'none', () => ({ parameters: stored }));
  return (
    <div className="flex items-center justify-between bg-gray-700 px-3 py-2 rounded text-sm">
      <span>
        <span className="text-gray-400">{index === 0 ? t('ord.ord1') : t('ord.ord2')} </span>
        <OrderInfoTip
          code={order.code}
          requires={est.data?.requires}
        />
        {' '}
        <span className="text-gray-400">{describeParams(stored, est.data?.requires, t)}</span>
        {order.status !== 'pending' && <span className="ml-2 text-xs text-gray-500">({statusLabel(order.status, t)})</span>}
      </span>
      {order.status === 'pending' && !disableCancel && (
        <button
          onClick={async () => {
            await cancelOrder.mutateAsync(order.id);
            onChanged();
          }}
          disabled={cancelOrder.isLoading}
          className="text-red-400 hover:text-red-300 text-xs disabled:opacity-50"
        >
          {t('common.cancel')}
        </button>
      )}
      {order.status === 'pending' && disableCancel && (
        <span title={t('ord.cancelSecondFirst')} className="text-gray-600 text-xs cursor-not-allowed">
          {t('common.cancel')}
        </span>
      )}
    </div>
  );
}

export default function OrdersPanel({ gameId, characters, nationId }: OrdersPanelProps) {
  const { t } = useLang();
  const queryClient = useQueryClient();
  const { data: orders } = useOrders(gameId, nationId);
  const validateOrders = useValidateOrders(gameId, nationId);
  const [, force] = useState(0);
  const [valModal, setValModal] = useState(false);

  const invalidResults = validateOrders.isSuccess
    ? (((validateOrders.data as any)?.results as any[] | undefined) ?? []).filter((r: any) => !r.valid)
    : [];

  useEffect(() => {
    if (validateOrders.isSuccess && invalidResults.length > 0) setValModal(true);
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [validateOrders.data]);

  return (
    <div className="bg-gray-800 rounded-lg border border-gray-700 p-4">
      <div className="flex items-center justify-between mb-4">
        <h2 className="text-lg font-bold text-mepbm-gold">{t('ord.title')}</h2>
        <button
          onClick={() => validateOrders.mutate()}
          disabled={validateOrders.isLoading}
          className="px-4 py-2 bg-blue-600 text-white rounded hover:bg-blue-500 transition disabled:opacity-50"
        >
          {validateOrders.isLoading ? t('ord.validating') : t('ord.validate')}
        </button>
      </div>

      {validateOrders.isSuccess && invalidResults.length === 0 && (
        <div className="mb-4 text-sm">
          <p className="text-green-400">{t('ord.allValid')}</p>
        </div>
      )}
      {valModal && invalidResults.length > 0 && (
        <ValidationModal
          title={t('ord.validateInvalid', { n: invalidResults.length })}
          items={invalidResults.map((r: any) => ({
            heading: `${r.characterName} [${r.orderCode}]`,
            errors: (r.errors as string[]).length > 0 ? (r.errors as string[]) : [t('ord.submitFail')],
          }))}
          onClose={() => setValModal(false)}
        />
      )}

      {characters.length === 0 && (
        <div className="text-gray-400">{t('ord.none')}</div>
      )}

      <div className="space-y-4">
        {characters.map((c) => (
          <CharacterOrderCard
            key={c.id}
            gameId={gameId}
            character={c}
            pending={(orders ?? []).filter((o) => o.characterId === c.id && o.status === 'pending').sort((a, b) => a.code - b.code)}
            onChanged={() => {
              queryClient.invalidateQueries(['orders', gameId]);
              force((x) => x + 1);
            }}
          />
        ))}
      </div>
    </div>
  );
}
