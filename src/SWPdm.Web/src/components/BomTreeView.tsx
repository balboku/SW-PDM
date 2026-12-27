import React, { useState, useEffect } from 'react';
import { ChevronRight, ChevronDown, File, Archive, Loader2, Download } from 'lucide-react';
import { getVersionChildren } from '../lib/api';
import { referenceLabel } from '../lib/vault-model';

interface BomNode {
  childVersionId?: number;
  childOriginalFileName?: string;
  packageRelativePath?: string;
  sourceReferencePath?: string;
  isVirtual?: boolean;
  isSuppressed?: boolean;
  quantity: number;
  childDocumentType?: string; // 根據實際 API 回傳欄位
  referenceStatus?: string;
  referenceIssue?: string;
  referenceMatchMethod?: string;
}

interface BomTreeViewProps {
  rootVersionId: number;
  onDownload: (versionId: number, fileName?: string) => void;
}

const BomTreeNode: React.FC<{ 
  node: BomNode, 
  depth: number;
  onDownload: (versionId: number, fileName?: string) => void;
}> = ({ node, depth, onDownload }) => {
  const [isExpanded, setIsExpanded] = useState(false);
  const [children, setChildren] = useState<BomNode[]>([]);
  const [isLoading, setIsLoading] = useState(false);
  const [hasLoaded, setHasLoaded] = useState(false);
  const [error, setError] = useState(false);

  // 判斷是否為組合件 (透過附檔名或 API 欄位)
  const displayFileName = node.childOriginalFileName || node.packageRelativePath || node.sourceReferencePath?.replace(/\\/g, '/').split('/').pop() || '未記錄檔名';
  const isAssembly = displayFileName.toLowerCase().endsWith('.sldasm') || node.childDocumentType === 'Assembly';

  const toggleExpand = async () => {
    if (isLoading || !isAssembly || !node.childVersionId) return;

    if (!hasLoaded) {
      setIsLoading(true);
      setError(false);
      try {
        const data = await getVersionChildren(node.childVersionId);
        setChildren(data);
        setHasLoaded(true);
        setIsExpanded(true);
        return;
      } catch (error) {
        console.error('Failed to load children', error);
        setError(true);
        setIsExpanded(true);
        return;
      } finally {
        setIsLoading(false);
      }
    }
    
    setIsExpanded(!isExpanded);
  };

  return (
    <div>
      <div 
        className={`flex items-center py-1.5 hover:bg-gray-800 transition-colors cursor-pointer text-sm`}
        style={{ paddingLeft: `${Math.min(depth, 5) * 16 + 8}px` }}
        onClick={toggleExpand}
      >
        <div className="min-w-5 shrink-0 flex justify-center items-center mr-1 text-gray-400">
          {!node.childVersionId ? (
            <span title={node.isVirtual ? '內嵌於父檔，不需要獨立圖檔。' : node.referenceIssue || '請在 SolidWorks 確認參照與旗標後重新入庫。'}
              className={'whitespace-nowrap text-[10px] px-1 rounded border ' + (node.isVirtual ? 'text-gray-300 border-gray-600' : 'text-red-300 bg-red-900/20 border-red-900/30')}>
              {referenceLabel(node)}
            </span>
          ) : isAssembly ? (
            <button type="button" aria-label={`${isExpanded ? '收合' : '展開'} ${displayFileName}`} aria-expanded={isExpanded}
              disabled={isLoading} onClick={event => { event.stopPropagation(); void toggleExpand(); }} className="rounded p-1 focus-visible:ring-2 focus-visible:ring-blue-400">{isLoading ? (
              <Loader2 size={14} className="animate-spin" />
            ) : isExpanded ? (
              <ChevronDown size={14} />
            ) : (
              <ChevronRight size={14} />
            )}</button>
          ) : (
            <span className="w-3.5" /> // Empty space alignment
          )}
        </div>
        {node.isSuppressed && node.childVersionId && <span className="mr-2 text-[10px] text-amber-300">抑制件</span>}
        
        <div className="mr-2 text-gray-400">
          {isAssembly ? <Archive size={16} className={node.childVersionId ? "text-yellow-500" : "text-gray-600"} /> : <File size={16} className={node.childVersionId ? "text-blue-400" : "text-gray-600"} />}
        </div>
        
        <span className={`min-w-0 flex-1 font-medium truncate ${node.childVersionId ? 'text-gray-200' : 'text-gray-400 italic'}`} title={`${displayFileName}\n${node.referenceIssue || node.referenceMatchMethod || ''}`}>
          {displayFileName}
        </span>
        
        {node.quantity > 0 && (
          <span className="text-gray-500 bg-gray-800 px-2 py-0.5 rounded text-xs ml-3 font-mono">
            Qty: {node.quantity}
          </span>
        )}
        
        {node.childVersionId && (
          <button
            onClick={(e) => {
              e.stopPropagation();
              onDownload(node.childVersionId!, node.childOriginalFileName || node.packageRelativePath);
            }}
            className="ml-2 p-1 text-gray-500 hover:text-[#D4AF37] hover:bg-gray-700/50 rounded transition-all"
            title="下載此檔案"
            aria-label={`下載 ${displayFileName}`}
          >
            <Download size={14} />
          </button>
        )}
      </div>
      {error && <div role="alert" className="m-2 rounded border border-red-800 p-3 text-xs text-red-200">
        子件尚未載入，請重試；這不代表沒有子件。
        <button onClick={toggleExpand} className="ml-2 underline">重新載入子件</button>
      </div>}

      {isExpanded && children.length > 0 && (
        <div className="flex flex-col relative before:absolute before:left-3 before:top-0 before:bottom-0 before:w-px before:bg-gray-700">
          {children.map((child, idx) => (
            <BomTreeNode 
              key={`${child.childVersionId}-${idx}`} 
              node={child} 
              depth={depth + 1} 
              onDownload={onDownload}
            />
          ))}
        </div>
      )}
      
      {isExpanded && hasLoaded && children.length === 0 && (
        <div style={{ paddingLeft: `${(depth + 1) * 20 + 8}px` }} className="text-xs text-gray-500 py-1 italic">
          此組合件沒有下層項目，不需再展開。
        </div>
      )}
    </div>
  );
};

export const BomTreeView: React.FC<BomTreeViewProps> = ({ rootVersionId, onDownload }) => {
  const [rootChildren, setRootChildren] = useState<BomNode[]>([]);
  const [isLoading, setIsLoading] = useState(false);
  const [error, setError] = useState(false);
  const [attempt, setAttempt] = useState(0);

  useEffect(() => {
    let active = true;
    const fetchRootChildren = async () => {
      setIsLoading(true);
      setError(false);
      setRootChildren([]);
      try {
        const data = await getVersionChildren(rootVersionId);
        if (active) setRootChildren(data);
      } catch (error) {
        console.error('Failed to load root children', error);
        if (active) setError(true);
      } finally {
        if (active) setIsLoading(false);
      }
    };

    if (rootVersionId) {
      void fetchRootChildren();
    }
    return () => { active = false; };
  }, [rootVersionId, attempt]);

  if (isLoading) {
    return (
      <div className="flex flex-col items-center justify-center py-8 text-gray-400">
        <Loader2 size={24} className="animate-spin mb-3 text-[#D4AF37]" />
        <span className="text-sm">載入 BOM 結構中...</span>
      </div>
    );
  }

  if (error) return <div role="alert" className="rounded border border-red-800 p-3 text-sm text-red-200">
    結構尚未載入，請重新載入；請勿據此判斷沒有子件。
    <button onClick={() => setAttempt(value => value + 1)} className="mt-2 block underline">重新載入結構</button>
  </div>;

  if (rootChildren.length === 0) {
    return <div className="p-4 text-sm text-gray-500 text-center bg-gray-800/20 rounded-lg border border-gray-800">無子零件或尚未解析 BOM。</div>;
  }

  return (
    <div className="border border-gray-800 rounded-lg bg-[#1a1a1a] overflow-hidden">
      <div className="px-4 py-2 border-b border-gray-800 bg-gray-800/30 text-xs font-semibold text-gray-400 tracking-wider">
        BOM 結構
      </div>
      <div className="py-2">
        {rootChildren.map((child, idx) => (
          <BomTreeNode 
            key={`${child.childVersionId}-${idx}`} 
            node={child} 
            depth={0} 
            onDownload={onDownload}
          />
        ))}
      </div>
    </div>
  );
};
