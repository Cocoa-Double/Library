using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Mono.Cecil;

namespace Cocoa.Lib.Editor.Hotfix
{
    public sealed partial class HotfixInjector
    {
        #region Private Helpers - Delegate Types

        private TypeReference GetDelegateType(MethodDefinition method, out MethodReference invoke)
        {
            List<TypeReference> parameters = new List<TypeReference>();
            if (method.HasThis)
            {
                TypeReference self = method.DeclaringType;
                parameters.Add(method.DeclaringType.IsValueType ? new ByReferenceType(self) : self);
            }

            for (int i = 0; i < method.Parameters.Count; i++)
            {
                parameters.Add(HotfixCecil.StripModifiers(method.Parameters[i].ParameterType));
            }

            TypeReference returnType = HotfixCecil.StripModifiers(method.ReturnType);
            bool isVoid = returnType.MetadataType == MetadataType.Void;
            bool reusable = parameters.Count <= MaxFuncArguments && (isVoid || IsGenericArgumentSafe(returnType));
            for (int i = 0; reusable && i < parameters.Count; i++)
            {
                reusable = IsGenericArgumentSafe(parameters[i]);
            }

            if (reusable)
            {
                return CreateFuncOrAction(parameters, isVoid ? null : returnType, out invoke);
            }

            return GetSignatureType(parameters, returnType, method, out invoke);
        }

        //== Func/Action 의 타입 인자로 넣어도 되는지. ref/out, 포인터, ref struct, 확인할 수 없는 값 타입은 안 됩니다.
        private static bool IsGenericArgumentSafe(TypeReference type)
        {
            if (type.IsByReference || type.IsPointer || type.IsFunctionPointer || type.IsPinned || type.IsRequiredModifier || type.IsOptionalModifier || type.IsSentinel)
            {
                return false;
            }

            if (type.MetadataType == MetadataType.TypedByReference || type.MetadataType == MetadataType.Void)
            {
                return false;
            }

            if (!type.IsValueType || type.IsPrimitive)
            {
                return true;
            }

            string name = type.GetElementType().FullName;
            if (name == "System.Span`1" || name == "System.ReadOnlySpan`1")
            {
                return false;
            }

            try
            {
                TypeDefinition definition = type.Resolve();
                if (definition == null)
                {
                    return false;
                }

                return !HotfixCecil.HasAttribute(definition, "System.Runtime.CompilerServices.IsByRefLikeAttribute");
            }
            catch (Exception)
            {
                return false;
            }
        }

        private TypeReference CreateFuncOrAction(List<TypeReference> parameters, TypeReference returnType, out MethodReference invoke)
        {
            bool isFunc = returnType != null;
            int arity = parameters.Count + (isFunc ? 1 : 0);
            if (arity == 0)
            {
                TypeReference action = new TypeReference("System", "Action", _module, _corlib, false);
                invoke = new MethodReference("Invoke", _module.TypeSystem.Void, action) { HasThis = true };
                CountFuncAction(action);
                return action;
            }

            TypeReference open = new TypeReference("System", (isFunc ? "Func`" : "Action`") + arity.ToString(CultureInfo.InvariantCulture), _module, _corlib, false);
            for (int i = 0; i < arity; i++)
            {
                open.GenericParameters.Add(new GenericParameter(open));
            }

            GenericInstanceType closed = new GenericInstanceType(open);
            for (int i = 0; i < parameters.Count; i++)
            {
                closed.GenericArguments.Add(parameters[i]);
            }

            if (isFunc)
            {
                closed.GenericArguments.Add(returnType);
            }

            CountFuncAction(closed);

            //== 제네릭 인스턴스의 메서드 참조는 열린 타입의 제네릭 인자(!0, !1 …)로 시그니처를 적습니다.
            invoke = new MethodReference("Invoke", isFunc ? (TypeReference)open.GenericParameters[parameters.Count] : _module.TypeSystem.Void, closed) { HasThis = true };
            for (int i = 0; i < parameters.Count; i++)
            {
                invoke.Parameters.Add(new ParameterDefinition(open.GenericParameters[i]));
            }

            return closed;
        }

        //== IL2CPP 는 참조 타입 인자끼리 제네릭 코드를 나눠 쓰지만 값 타입 인자는 인스턴스화마다 코드를 따로 만듭니다. 크기 가늠용으로 셉니다.
        private void CountFuncAction(TypeReference type)
        {
            if (!_funcActionTypes.Add(type.FullName))
            {
                return;
            }

            _stats.FuncActionTypes++;
            if (type is GenericInstanceType generic)
            {
                for (int i = 0; i < generic.GenericArguments.Count; i++)
                {
                    if (generic.GenericArguments[i].IsValueType)
                    {
                        _stats.ValueTypeFuncActionTypes++;
                        break;
                    }
                }
            }
        }

        private TypeReference GetSignatureType(List<TypeReference> parameters, TypeReference returnType, MethodDefinition source, out MethodReference invoke)
        {
            StringBuilder key = new StringBuilder(returnType.FullName).Append('(');
            for (int i = 0; i < parameters.Count; i++)
            {
                key.Append(parameters[i].FullName).Append(',');
            }

            string signatureKey = key.ToString();
            if (_signatureTypes.TryGetValue(signatureKey, out TypeReference existing))
            {
                invoke = FindInvoke((TypeDefinition)existing);
                return existing;
            }

            TypeReference multicast = new TypeReference("System", "MulticastDelegate", _module, _corlib, false);
            TypeDefinition signature = new TypeDefinition(string.Empty, "Sig_" + _stats.SignatureTypes.ToString(CultureInfo.InvariantCulture),
                TypeAttributes.NestedPublic | TypeAttributes.Sealed | TypeAttributes.Class, multicast);
            _stats.SignatureTypes++;
            _stats.AddedTypes++;

            MethodDefinition ctor = new MethodDefinition(".ctor",
                MethodAttributes.Public | MethodAttributes.HideBySig | MethodAttributes.SpecialName | MethodAttributes.RTSpecialName, _module.TypeSystem.Void)
            {
                ImplAttributes = MethodImplAttributes.Runtime | MethodImplAttributes.Managed
            };
            ctor.Parameters.Add(new ParameterDefinition("object", ParameterAttributes.None, _module.TypeSystem.Object));
            ctor.Parameters.Add(new ParameterDefinition("method", ParameterAttributes.None, _module.TypeSystem.IntPtr));
            signature.Methods.Add(ctor);

            MethodDefinition invokeMethod = new MethodDefinition("Invoke",
                MethodAttributes.Public | MethodAttributes.HideBySig | MethodAttributes.NewSlot | MethodAttributes.Virtual, returnType)
            {
                ImplAttributes = MethodImplAttributes.Runtime | MethodImplAttributes.Managed
            };

            int offset = source.HasThis ? 1 : 0;
            for (int i = 0; i < parameters.Count; i++)
            {
                ParameterAttributes attributes = ParameterAttributes.None;
                string name = i < offset ? "self" : source.Parameters[i - offset].Name;
                if (i >= offset && source.Parameters[i - offset].IsOut)
                {
                    attributes |= ParameterAttributes.Out;
                }

                invokeMethod.Parameters.Add(new ParameterDefinition(string.IsNullOrEmpty(name) ? "arg" + i : name, attributes, parameters[i]));
            }

            signature.Methods.Add(invokeMethod);
            _slots.NestedTypes.Add(signature);
            _signatureTypes.Add(signatureKey, signature);
            invoke = invokeMethod;
            return signature;
        }

        private static MethodReference FindInvoke(TypeDefinition signature)
        {
            for (int i = 0; i < signature.Methods.Count; i++)
            {
                if (signature.Methods[i].Name == "Invoke")
                {
                    return signature.Methods[i];
                }
            }

            throw new InvalidOperationException("Invoke 가 없는 시그니처 타입입니다.");
        }

        #endregion
    }
}
