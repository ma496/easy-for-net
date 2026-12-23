'use client'

import * as React from 'react'
import AnimateHeight from 'react-animate-height'
import { ChevronDown, ChevronUp } from 'lucide-react'
import { useTranslation } from '@/i18n'
import { cn } from '@/lib/utils'

/** A single node in the TreeView data structure, optionally carrying child nodes and arbitrary attached data. */
export interface TreeNode {
  id: string
  label: string
  children?: TreeNode[]
  data?: unknown
  show?: boolean
}

/** Props for the TreeView component, which renders a hierarchical list of TreeNodes with optional checkboxes and click handlers. */
interface TreeViewProps {
  data: TreeNode[]
  className?: string
  contentClassName?: string
  defaultExpandedIds?: string[]
  defaultSelectedIds?: string[]
  onSelectionChange?: (selectedIds: string[]) => void
  onNodeClick?: (node: TreeNode) => void
  enableSelection?: boolean
  expandAll?: boolean
}

type SelectionState = {
  [key: string]: boolean
}

interface TreeViewItemProps extends TreeNode {
  level: number
  defaultExpanded?: boolean
  contentClassName?: string
  selectedState: SelectionState
  intermediateState: Set<string>
  onSelectionChange: (id: string, checked: boolean) => void
  onNodeClick?: (node: TreeNode) => void
  getDescendantIds: (node: TreeNode) => string[]
  getAncestorIds: (id: string) => string[]
  enableSelection: boolean
  defaultExpandedIds: string[]
  expandAll?: boolean
  show?: boolean
}

/**
 * TreeViewItem renders a single node in the tree with its checkbox (when selection is enabled), expand/collapse toggle, and label, recursively rendering children with an animated height transition.
 * It is a client component used internally by TreeView.
 */
const TreeViewItem = ({
  id,
  label,
  children,
  level,
  data,
  defaultExpanded = false,
  contentClassName,
  selectedState,
  intermediateState,
  onSelectionChange,
  onNodeClick,
  getDescendantIds,
  getAncestorIds,
  enableSelection,
  defaultExpandedIds,
  expandAll,
  show = true,
}: TreeViewItemProps) => {
  const { t } = useTranslation()
  // Generated, not taken from the node: two trees on one page may use the same node ids.
  const labelId = React.useId()
  const [isOpen, setIsOpen] = React.useState(defaultExpanded || !!expandAll)
  const [height, setHeight] = React.useState<'auto' | number>(defaultExpanded || expandAll ? 'auto' : 0)

  const hasChildren = children && children.length > 0
  const isSelected = selectedState[id] || false
  const isIntermediate = intermediateState.has(id)

  const toggleOpen = () => {
    if (hasChildren) {
      setIsOpen(!isOpen)
      setHeight(isOpen ? 0 : 'auto')
    }
  }

  const handleClick = () => {
    onNodeClick?.({ id, label, children, data })
  }

  const handleCheckboxChange = (e: React.ChangeEvent<HTMLInputElement>) => {
    const checked = e.target.checked
    onSelectionChange(id, checked)
    e.stopPropagation()
  }

  // Turning on `expandAll` or `defaultExpanded` opens the item, whatever the user had collapsed.
  const [expandProps, setExpandProps] = React.useState({ expandAll, defaultExpanded })
  if (expandProps.expandAll !== expandAll || expandProps.defaultExpanded !== defaultExpanded) {
    setExpandProps({ expandAll, defaultExpanded })
    if (expandAll || defaultExpanded) {
      setIsOpen(true)
      setHeight('auto')
    }
  }

  if (!show) return null

  return (
    <div className="w-full">
      <div className={cn('flex w-full items-center rounded-md px-3 py-1.5 text-sm font-medium text-foreground transition-colors', 'hover:bg-surface-2')} style={{ paddingInlineStart: `${level * 1}rem` }}>
        <div className="flex items-center gap-2">
          {enableSelection && (
            <input
              type="checkbox"
              checked={isSelected}
              ref={(input) => {
                if (input) {
                  input.indeterminate = isIntermediate && !isSelected
                }
              }}
              onChange={handleCheckboxChange}
              aria-labelledby={labelId}
              className="form-checkbox"
            />
          )}
          {hasChildren && (
            <button
              type="button"
              onClick={toggleOpen}
              aria-expanded={isOpen}
              aria-label={t('common.itemsIn', { name: label }) || `Items in ${label}`}
              className="-m-1 grid size-6 shrink-0 cursor-pointer place-content-center rounded-sm text-muted-foreground hover:text-foreground focus-visible:ring-2 focus-visible:ring-primary focus-visible:outline-hidden"
            >
              {isOpen ? <ChevronUp className="h-4 w-4" /> : <ChevronDown className="h-4 w-4" />}
            </button>
          )}
          {!hasChildren && <span className="w-4" />}
          {onNodeClick ? (
            <button type="button" id={labelId} onClick={handleClick} className="cursor-pointer rounded-sm text-start focus-visible:ring-2 focus-visible:ring-primary focus-visible:outline-hidden">
              {label}
            </button>
          ) : (
            <span id={labelId}>{label}</span>
          )}
        </div>
      </div>
      {hasChildren && (
        <AnimateHeight duration={300} height={height} className={cn('overflow-hidden', contentClassName)}>
          <div>
            {children.map((child) => (
              <TreeViewItem
                key={child.id}
                {...child}
                level={level + 1}
                defaultExpanded={expandAll || defaultExpandedIds.includes(child.id)}
                contentClassName={contentClassName}
                selectedState={selectedState}
                intermediateState={intermediateState}
                onSelectionChange={onSelectionChange}
                onNodeClick={onNodeClick}
                getDescendantIds={getDescendantIds}
                getAncestorIds={getAncestorIds}
                enableSelection={enableSelection}
                defaultExpandedIds={defaultExpandedIds}
                expandAll={expandAll}
                show={child.show}
              />
            ))}
          </div>
        </AnimateHeight>
      )}
    </div>
  )
}

/**
 * Builds the selection state for the given ids, marking every parent whose children are all selected as selected too.
 */
const buildSelectionState = (nodes: TreeNode[], selectedIds: string[]): SelectionState => {
  const state: SelectionState = {}
  selectedIds.forEach((id) => {
    state[id] = true
  })

  const calculateParentStates = (currentNodes: TreeNode[]) => {
    currentNodes.forEach((node) => {
      if (node.children && node.children.length > 0) {
        calculateParentStates(node.children)
        if (node.children.every((child) => state[child.id] === true)) {
          state[node.id] = true
        }
      }
    })
  }

  if (selectedIds.length > 0) {
    calculateParentStates(nodes)
  }

  return state
}

/**
 * TreeView is a client component that renders a hierarchical list of TreeNode data with support for parent/child checkbox selection state, expand/collapse, and selection/click callbacks.
 */
export const TreeView = ({
  data,
  className,
  contentClassName,
  defaultExpandedIds = [],
  defaultSelectedIds = [],
  onSelectionChange,
  onNodeClick,
  enableSelection = false,
  expandAll = false,
}: TreeViewProps) => {
  const [selectedState, setSelectedState] = React.useState<SelectionState>(() => buildSelectionState(data, defaultSelectedIds))

  // Re-derive the selection when the selected ids change, and also when the nodes change: a parent's
  // checked state depends on the children in `data`, so a new set of nodes (e.g. another permission
  // group) must be recalculated or its parents render unchecked with every child checked.
  const selectedIdsKey = JSON.stringify(defaultSelectedIds)
  const [selectionSource, setSelectionSource] = React.useState({ data, selectedIdsKey })
  if (selectionSource.data !== data || selectionSource.selectedIdsKey !== selectedIdsKey) {
    setSelectionSource({ data, selectedIdsKey })
    setSelectedState(buildSelectionState(data, defaultSelectedIds))
  }

  // Simplified node mapping
  const nodeMap = React.useMemo(() => {
    const map = new Map<string, TreeNode>()
    const addToMap = (node: TreeNode) => {
      map.set(node.id, node)
      if (node.children) {
        node.children.forEach(addToMap)
      }
    }
    data.forEach(addToMap)
    return map
  }, [data])

  // Simplified descendant and ancestor functions
  const getDescendantIds = React.useCallback((node: TreeNode): string[] => {
    const descendants: string[] = []
    const traverse = (currentNode: TreeNode) => {
      if (currentNode.children) {
        currentNode.children.forEach((child) => {
          descendants.push(child.id)
          traverse(child)
        })
      }
    }
    traverse(node)
    return descendants
  }, [])

  const parentChildMap = React.useMemo(() => {
    const map = new Map<string, string>()
    const processNode = (node: TreeNode, parentId?: string) => {
      if (parentId !== undefined) {
        map.set(node.id, parentId)
      }
      if (node.children) {
        node.children.forEach((child) => processNode(child, node.id))
      }
    }
    data.forEach((node) => processNode(node))
    return map
  }, [data])

  const getAncestorIds = React.useCallback(
    (id: string): string[] => {
      const ancestors: string[] = []
      let currentId = id
      while (parentChildMap.has(currentId)) {
        const parentId = parentChildMap.get(currentId)!
        ancestors.push(parentId)
        currentId = parentId
      }
      return ancestors
    },
    [parentChildMap],
  )

  // Improved selection handler
  const handleSelectionChange = React.useCallback(
    (id: string, checked: boolean) => {
      setSelectedState((prev) => {
        const newState = { ...prev }
        newState[id] = checked

        // Handle descendants
        const node = nodeMap.get(id)
        if (node) {
          getDescendantIds(node).forEach((descendantId) => {
            newState[descendantId] = checked
          })
        }

        // Handle ancestors - check if all siblings are selected
        const ancestors = getAncestorIds(id)
        ancestors.forEach((ancestorId) => {
          const ancestorNode = nodeMap.get(ancestorId)
          if (ancestorNode && ancestorNode.children) {
            // Check if all children are checked to update parent state
            const allChildrenSelected = ancestorNode.children.every((child) => {
              const childId = child.id
              return newState[childId] === true
            })
            const someChildrenSelected = ancestorNode.children.some((child) => {
              const childId = child.id
              return newState[childId] === true
            })

            // Update parent state based on children
            if (allChildrenSelected) {
              newState[ancestorId] = true
            } else if (!someChildrenSelected) {
              newState[ancestorId] = false
            } else {
              // Some but not all children selected - parent should be unchecked
              newState[ancestorId] = false
            }
          }
        })

        return newState
      })
    },
    [nodeMap, getDescendantIds, getAncestorIds],
  )

  // The parents with some but not all of their leaves selected, shown indeterminate.
  const intermediateState = React.useMemo(() => {
    const newIntermediateState = new Set<string>()

    const processNode = (node: TreeNode): { checked: number; total: number } => {
      if (!node.children || node.children.length === 0) {
        return { checked: selectedState[node.id] ? 1 : 0, total: 1 }
      }

      // Calculate counts from children
      const counts = node.children.map(processNode)
      const checkedCount = counts.reduce((sum, count) => sum + count.checked, 0)
      const totalCount = counts.reduce((sum, count) => sum + count.total, 0)

      // If some children are checked but not all, mark as intermediate
      if (checkedCount > 0 && checkedCount < totalCount) {
        newIntermediateState.add(node.id)
      }

      return {
        checked: selectedState[node.id] ? totalCount : checkedCount,
        total: totalCount,
      }
    }

    data.forEach(processNode)
    return newIntermediateState
  }, [data, selectedState])

  // Use a ref to store the latest onSelectionChange to avoid dependency issues
  const onSelectionChangeRef = React.useRef(onSelectionChange)
  React.useEffect(() => {
    onSelectionChangeRef.current = onSelectionChange
  }, [onSelectionChange])

  // Track last signalled IDs to prevent redundant calls
  const lastSignaledIdsRef = React.useRef<string>('')

  // Notify parent of selection changes
  React.useEffect(() => {
    const selectedIds = Object.entries(selectedState)
      .filter(([, selected]) => selected)
      .map(([id]) => id)
      .sort()

    const signaledIds = JSON.stringify(selectedIds)
    if (signaledIds !== lastSignaledIdsRef.current) {
      lastSignaledIdsRef.current = signaledIds
      onSelectionChangeRef.current?.(selectedIds)
    }
  }, [selectedState])

  return (
    <div className={cn('w-full', className)}>
      {data.map((item) => (
        <TreeViewItem
          key={item.id}
          {...item}
          level={1}
          defaultExpanded={expandAll || defaultExpandedIds.includes(item.id)}
          contentClassName={contentClassName}
          selectedState={selectedState}
          intermediateState={intermediateState}
          onSelectionChange={handleSelectionChange}
          onNodeClick={onNodeClick}
          getDescendantIds={getDescendantIds}
          getAncestorIds={getAncestorIds}
          enableSelection={enableSelection}
          defaultExpandedIds={defaultExpandedIds}
          expandAll={expandAll}
          show={item.show}
        />
      ))}
    </div>
  )
}
