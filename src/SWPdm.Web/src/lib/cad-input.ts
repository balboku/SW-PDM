export const cadFileError = (file: Pick<File, 'name' | 'size'>): string => {
  if (!/\.sld(prt|asm|drw)$/i.test(file.name)) return '檔案格式不支援。請重新選擇 .SLDPRT、.SLDASM 或 .SLDDRW。';
  if (!file.size) return '檔案是空的。請先在 SolidWorks 儲存，再重新選擇檔案。';
  return '';
};

export const cadRequestError = (error: unknown, fallback: string): string => {
  const data = (error as { response?: { data?: { errors?: Record<string, unknown>; detail?: string } } })?.response?.data;
  for (const [key, value] of Object.entries(data?.errors ?? {})) {
    if (!/^files?$/i.test(key)) continue;
    const message = (Array.isArray(value) ? value : [value]).find(v => typeof v === 'string' && v.trim());
    if (message) return '檔案驗證失敗：' + message + ' 請確認檔案後重新選擇。';
  }
  return typeof data?.detail === 'string' && data.detail.trim() ? data.detail : fallback;
};
